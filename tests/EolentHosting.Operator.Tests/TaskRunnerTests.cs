using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Tests;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Rendering;
using EolentHosting.Operator.Work;

namespace EolentHosting.Operator.Tests;

/// <summary>What the operator does with one task (T9, T13, T14), the Console being a stub and the engine a recording one.</summary>
public sealed class TaskRunnerTests : IDisposable
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string SecretValue = "smtp-secret-value-0451";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly string _work = Directory.CreateTempSubdirectory("operator-runner").FullName;
    private readonly FakeEngine _engine = new();

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private static ClaimedTask Claim(string kind, object instructions) => new(Guid.NewGuid(), Guid.NewGuid(), kind, Guid.NewGuid(), JsonSerializer.SerializeToElement(instructions, instructions.GetType(), Web));

    private static DeployInstructions Deploy(string? digest = Digest) => new(
        "tickets", 3, 2, digest!, null, "Single", "Oidc", 512,
        new Dictionary<string, string>
        {
            ["AUTHENTICATION_AUTHORITY"] = "https://login.example.test",
            ["AUTHENTICATION_AUDIENCE"] = "audience-of-the-api",
            ["WEB_CLIENT_ID"] = "client-1",
            ["WEB_SCOPE"] = "openid profile email",
            ["ADMINISTRATOR_EMAIL"] = "admin@example.test",
        },
        new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = "pw-of-the-database", ["Smtp__Password"] = SecretValue });

    private TaskRunner Runner(Func<HttpRequestMessage, HttpResponseMessage>? console = null)
        => new(new ConsoleClient(new HttpClient(new Stub(console ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound)))) { BaseAddress = new Uri("http://console.test") }), _engine, new ServerProfile(), _work);

    private static HttpResponseMessage Archive(byte[] archive, string? sha = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
        response.Headers.Add(ConsoleClient.ChecksumHeader, sha ?? Convert.ToHexStringLower(SHA256.HashData(archive)));
        return response;
    }

    private static BuildInstructions Build(byte[] archive, string? sha = null) => new("tickets", 3, Guid.NewGuid(), sha ?? Convert.ToHexStringLower(SHA256.HashData(archive)), null);

    [Fact]
    public async Task T9_a_build_is_unpacked_for_the_engine_which_gets_the_files_and_the_folder_is_gone_afterwards()
    {
        var archive = Archives.With(("note.txt", "hello"));
        string? seen = null;
        _engine.OnBuild = static (_, folder) => Task.FromResult(new BuildResult(Digest, null) with { HostImageDigest = Digest });
        _engine.Seen = folder => seen = File.ReadAllText(Path.Combine(folder, "note.txt"));
        var outcome = await Runner(_ => Archive(archive)).RunAsync(Claim(TaskKinds.Build, Build(archive)), CancellationToken.None);
        Assert.Equal(("Succeeded", null), (outcome.Outcome, outcome.FailureCode));
        Assert.Equal("hello", seen);
        Assert.Equal(Digest, outcome.Result!.Value.GetProperty("hostImageDigest").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_work, "builds")));
    }

    [Fact]
    public async Task T9_T14_a_wrong_checksum_and_a_bad_archive_fail_the_task_with_the_code_of_the_source_and_the_engine_is_not_asked()
    {
        var archive = Archives.With(("note.txt", "hello"));
        var wrong = await Runner(_ => Archive(archive)).RunAsync(Claim(TaskKinds.Build, Build(archive, new string('a', 64))), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Source.Refused"), (wrong.Outcome, wrong.FailureCode));
        var hostile = Archives.Then(Archives.Entry("../outside", "x"));
        var bad = await Runner(_ => Archive(hostile)).RunAsync(Claim(TaskKinds.Build, Build(hostile)), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Source.Refused"), (bad.Outcome, bad.FailureCode));
        Assert.Equal(0, _engine.Calls);
        Assert.DoesNotContain("outside\n", bad.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T11_T14_a_source_that_the_console_does_not_give_or_cannot_give_is_unavailable()
    {
        var archive = Archives.With(("note.txt", "hello"));
        var none = await Runner().RunAsync(Claim(TaskKinds.Build, Build(archive)), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Source.Unavailable"), (none.Outcome, none.FailureCode));
        var down = await Runner(static _ => throw new HttpRequestException("down")).RunAsync(Claim(TaskKinds.Build, Build(archive)), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Source.Unavailable"), (down.Outcome, down.FailureCode));
        Assert.Equal(0, _engine.Calls);
    }

    [Fact]
    public async Task F3_T14_instructions_that_the_renderer_refuses_fail_with_its_code_and_nothing_is_started()
    {
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy("not-a-digest")), CancellationToken.None);
        Assert.Equal(("Failed", RenderRefusedException.Code), (outcome.Outcome, outcome.FailureCode));
        Assert.Equal("Operator.Render.Refused", RenderRefusedException.Code);
        Assert.Contains("/hostImageDigest", outcome.LogTail, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-digest", outcome.LogTail, StringComparison.Ordinal);
        Assert.Equal(0, _engine.Calls);

        var unknownField = new ClaimedTask(Guid.NewGuid(), Guid.NewGuid(), TaskKinds.Deploy, Guid.NewGuid(), JsonDocument.Parse("""{"application":"tickets","privileged":true}""").RootElement);
        var refused = await Runner().RunAsync(unknownField, CancellationToken.None);
        Assert.Equal(RenderRefusedException.Code, refused.FailureCode);
    }

    [Fact]
    public async Task T9_a_deployment_is_rendered_and_given_to_the_engine_and_what_it_reports_is_carried_back()
    {
        _engine.OnDeploy = (instructions, rendered) =>
        {
            Assert.Contains("tickets", rendered.ComposeFile, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretValue, rendered.ComposeFile, StringComparison.Ordinal);
            Assert.Equal(SecretValue, rendered.Environment["Smtp__Password"]);
            return Task.FromResult(new DeployResult(true, "20261215101720_Initial", false, 900));
        };
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy()), CancellationToken.None);
        Assert.Equal("Succeeded", outcome.Outcome);
        Assert.Equal("20261215101720_Initial", outcome.Result!.Value.GetProperty("latestMigration").GetString());
    }

    [Fact]
    public async Task T14_C1_a_secret_in_the_log_of_a_failure_is_replaced_by_its_name_before_it_leaves()
    {
        _engine.OnDeploy = static (_, _) => throw new EngineException("Operator.Engine.Failed", $"connecting with Smtp__Password={SecretValue} and pw-of-the-database failed");
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy()), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Engine.Failed"), (outcome.Outcome, outcome.FailureCode));
        Assert.DoesNotContain(SecretValue, outcome.LogTail, StringComparison.Ordinal);
        Assert.DoesNotContain("pw-of-the-database", outcome.LogTail, StringComparison.Ordinal);
        Assert.Contains("<Smtp__Password>", outcome.LogTail, StringComparison.Ordinal);
        Assert.Contains("<POSTGRES_PASSWORD>", outcome.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T14_an_unexpected_exception_says_what_kind_it_was_and_never_what_it_said()
    {
        _engine.OnDeploy = static (_, _) => throw new InvalidOperationException($"the password {SecretValue} is wrong");
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy()), CancellationToken.None);
        Assert.Equal(("Failed", FailureCodes.TaskFailed), (outcome.Outcome, outcome.FailureCode));
        Assert.DoesNotContain(SecretValue, outcome.LogTail, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", outcome.LogTail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a code")]
    [InlineData("Operator.Engine")]
    [InlineData("Operator.Engine.Failed.Again")]
    [InlineData("")]
    public async Task T14_a_failure_code_of_the_engine_that_is_not_in_three_parts_becomes_the_default(string code)
    {
        _engine.OnDeploy = (_, _) => throw new EngineException(code);
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy()), CancellationToken.None);
        Assert.Equal(EngineException.DefaultCode, outcome.FailureCode);
    }

    [Fact]
    public async Task T14_a_kind_that_is_not_known_fails_and_the_process_goes_on()
    {
        var outcome = await Runner().RunAsync(Claim("backups.make", new { }), CancellationToken.None);
        Assert.Equal(("Failed", "Operator.Task.Unsupported"), (outcome.Outcome, outcome.FailureCode));
        Assert.Equal(0, _engine.Calls);
    }

    [Fact]
    public async Task T9_start_stop_and_prune_are_done_by_the_engine()
    {
        var runner = Runner();
        foreach (var (kind, instructions) in new (string, object)[] { (TaskKinds.Start, new ApplicationInstructions("tickets", 3)), (TaskKinds.Stop, new ApplicationInstructions("tickets", 3)), (TaskKinds.Prune, new PruneInstructions("tickets", [3, 2])), (TaskKinds.Remove, new RemoveInstructions("tickets")) })
        {
            Assert.Equal("Succeeded", (await runner.RunAsync(Claim(kind, instructions), CancellationToken.None)).Outcome);
        }

        Assert.Equal(["start", "stop", "prune", "remove"], _engine.Log);
    }

    [Fact]
    public async Task T13_a_cancel_stops_the_work_and_is_reported_as_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        _engine.OnDeploy = async (_, _) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancel.Token);
            return new DeployResult();
        };
        var outcome = await Runner().RunAsync(Claim(TaskKinds.Deploy, Deploy()), cancel.Token);
        Assert.Equal("Cancelled", outcome.Outcome);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private sealed class FakeEngine : IEngine
    {
        public int Calls { get; private set; }

        public List<string> Log { get; } = [];

        public Func<BuildInstructions, string, Task<BuildResult>> OnBuild { get; set; } = static (_, _) => Task.FromResult(new BuildResult(Digest));

        public Action<string>? Seen { get; set; }

        public Func<DeployInstructions, RenderedDeployment, Task<DeployResult>> OnDeploy { get; set; } = static (_, _) => Task.FromResult(new DeployResult());

        public Task<BuildResult> BuildAsync(BuildInstructions instructions, string sourceFolder, CancellationToken cancellationToken)
        {
            Calls++;
            Seen?.Invoke(sourceFolder);
            return OnBuild(instructions, sourceFolder);
        }

        public Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken)
        {
            Calls++;
            return OnDeploy(instructions, rendered);
        }

        public Task StartAsync(ApplicationInstructions instructions, CancellationToken cancellationToken)
        {
            Calls++;
            Log.Add("start");
            return Task.CompletedTask;
        }

        public Task StopAsync(ApplicationInstructions instructions, CancellationToken cancellationToken)
        {
            Calls++;
            Log.Add("stop");
            return Task.CompletedTask;
        }

        public Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken)
        {
            Calls++;
            Log.Add("prune");
            return Task.CompletedTask;
        }

        public Task RemoveAsync(RemoveInstructions instructions, CancellationToken cancellationToken)
        {
            Calls++;
            Log.Add("remove");
            return Task.CompletedTask;
        }

        public Task<EngineObservation> ObserveAsync(CancellationToken cancellationToken) => Task.FromResult(new EngineObservation([], 0));
    }
}
