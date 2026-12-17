using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator;
using EolentHosting.Operator.Databases;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Rendering;
using EolentHosting.Operator.Work;

namespace EolentHosting.Applications.Tests;

/// <summary>The operator process against the real Console, with a recording engine (PRD, T9 to T14, D1, A3, A6, A8).</summary>
[Collection("postgresql")]
public sealed class OperatorProcessTests(PostgreSql database) : IAsyncLifetime
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string _work = Directory.CreateTempSubdirectory("operator-process").FullName;
    private readonly List<(CancellationTokenSource Stop, Task Run)> _running = [];
    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;

    public Task InitializeAsync()
    {
        _host = database.Host();
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var (stop, run) in _running)
        {
            await stop.CancelAsync();
            await run;
            stop.Dispose();
        }

        _admin.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_host.Uploads, recursive: true);
        Directory.Delete(_work, recursive: true);
        Assert.True(_host.Faults.Entries.Count == 0, string.Join(Environment.NewLine, _host.Faults.Entries));
    }

    private static readonly OperatorSettings Quick = new()
    {
        ConsoleUrl = new Uri("http://console.test"),
        HeartbeatInterval = TimeSpan.FromMilliseconds(40),
        ReportInterval = TimeSpan.FromMilliseconds(40),
        ReportTimeout = TimeSpan.FromMilliseconds(150),
        IdleInterval = TimeSpan.FromMilliseconds(20),
        GiveUpResultAfter = TimeSpan.FromSeconds(5),
        Waits = (TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40)),
    };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : ApplicationsApiHost.Json(body) };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : await ApplicationsApiHost.ReadAsync(response));
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await SendAsync(_admin, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private async Task<string> ApplicationAsync(string slug)
    {
        var (status, body) = await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = slug, slug });
        Assert.Equal(HttpStatusCode.Created, status);
        var path = "/api/v1/applications/" + body.GetProperty("id").GetString();
        foreach (var name in (await SendAsync(_admin, HttpMethod.Get, path + "/configuration")).Body.GetProperty("missing").EnumerateArray())
        {
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(_admin, HttpMethod.Post, path + "/settings", new { name = name.GetString(), value = "https://idp.example.com" })).Status);
        }

        Assert.Equal(HttpStatusCode.Created, (await SendAsync(_admin, HttpMethod.Post, path + "/secrets", new { name = "Smtp__Password", value = "smtp-secret-value-0451" })).Status);
        return path;
    }

    private async Task<JsonElement> DeployAsync(string path, string content = "one")
    {
        using var body = new ByteArrayContent(Archives.With(("note.txt", content)));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using var response = await _admin.PostAsync(new Uri(path + "/uploads", UriKind.Relative), body);
        var upload = await ApplicationsApiHost.ReadAsync(response);
        Assert.True(response.IsSuccessStatusCode, upload.ToString());
        var (status, deployment) = await SendAsync(_admin, HttpMethod.Post, path + "/deployments", new { uploadId = upload.GetProperty("id").GetString() });
        Assert.True(status == HttpStatusCode.Created, deployment.ToString());
        return deployment;
    }

    private async Task<string?> BuildStateAsync(string path)
        => (await GetAsync(path + "/tasks")).GetProperty("items").EnumerateArray().First(static t => t.GetProperty("kind").GetString() == TaskKinds.Build).GetProperty("state").GetString();

    private Task<JsonElement> DeploymentAsync(string path, JsonElement deployment) => GetAsync($"{path}/deployments/{deployment.GetProperty("id").GetString()}");

    // Starts the operator on the Console, as a process would: its own loop, the runner and the engine.
    private void Start(IEngine engine, HttpClient? console = null, IDatabases? databases = null)
    {
        var client = new ConsoleClient(console ?? _host.Operator());
        var loop = new OperatorLoop(client, new TaskRunner(client, engine, new ServerProfile(), _work), engine, new FixedMemory(), Quick, new SkewedClock(_host.Clock.GetUtcNow() - DateTimeOffset.UtcNow), static _ => { }, databases);
        var stop = new CancellationTokenSource();
        _running.Add((stop, Task.Run(() => loop.RunAsync(stop.Token))));
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < until, "Timed out waiting for " + what);
            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task T9_T10_T13_a_deployment_is_built_and_run_by_the_operator_and_what_runs_is_reported_back()
    {
        var path = await ApplicationAsync("tickets");
        var engine = new Recording();
        var deployment = await DeployAsync(path, "hello");
        Start(engine);
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Succeeded", "the deployment");

        // The source it built from, the file it was given, and the secret that is only in the environment.
        Assert.Equal("hello", engine.BuiltNote);
        Assert.Contains("tickets", engine.Rendered!.ComposeFile, StringComparison.Ordinal);
        Assert.DoesNotContain("smtp-secret-value-0451", engine.Rendered.ComposeFile, StringComparison.Ordinal);
        Assert.Equal("smtp-secret-value-0451", engine.Rendered.Environment["Smtp__Password"]);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_work, "builds")));

        // The report: the state and sizes of the application, and the server's memory next to the limits.
        await UntilAsync(async () => (await GetAsync(path)).GetProperty("observedState").GetString() == "Running", "the observed state");
        var application = await GetAsync(path);
        Assert.Equal((4096L, 64L), (application.GetProperty("databaseBytes").GetInt64(), application.GetProperty("keyRingBytes").GetInt64()));
        var server = await GetAsync("/api/v1/server");
        Assert.Equal((8_000_000_000L, 3_000_000_000L, 512), (server.GetProperty("memoryTotalBytes").GetInt64(), server.GetProperty("memoryFreeBytes").GetInt64(), server.GetProperty("limitsMegabytes").GetInt32()));
    }

    [Fact]
    public async Task T13_a_long_build_keeps_sending_heartbeats_and_a_cancel_stops_it_and_is_reported_as_cancelled()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        var engine = new Recording
        {
            OnBuild = static async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new BuildResult(Digest);
        }
        };
        Start(engine);
        await UntilAsync(() => Task.FromResult(engine.BuildStarted), "the build");
        Assert.Equal("Running", await BuildStateAsync(path));

        // Longer than any gap between two heartbeats: it is still running, not lost.
        await Task.Delay(300);
        Assert.Equal("Running", await BuildStateAsync(path));

        // A heartbeat that is written at the same moment makes the Console answer 409: a person tries again, so does the test.
        var cancel = HttpStatusCode.Conflict;
        for (var attempt = 0; attempt < 10 && cancel == HttpStatusCode.Conflict; attempt++)
        {
            cancel = (await SendAsync(_admin, HttpMethod.Post, $"{path}/deployments/{deployment.GetProperty("id").GetString()}/actions/cancel")).Status;
            if (cancel == HttpStatusCode.Conflict)
            {
                await Task.Delay(100);
            }
        }

        Assert.Equal(HttpStatusCode.Accepted, cancel);
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Cancelled", "the cancelled deployment");
        Assert.True(engine.BuildCancelled);
    }

    [Fact]
    public async Task T13_a_console_that_cannot_be_reached_is_waited_for_and_the_work_is_done_when_it_is_back()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        var down = new Flaky(failures: 12, request => true);
        Start(new Recording(), _host.OperatorThrough(inner => { down.InnerHandler = inner; return down; }));
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Succeeded", "the deployment after the Console came back");
        Assert.True(down.Failed >= 12);
    }

    [Fact]
    public async Task T5_T13_a_result_whose_answer_was_lost_is_sent_again_and_counts_once()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        // The Console takes the result of the build and the answer is lost: the operator sends it again.
        var lost = new Flaky(failures: 1, request => request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal), afterSending: true);
        Start(new Recording(), _host.OperatorThrough(inner => { lost.InnerHandler = inner; return lost; }));
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Succeeded", "the deployment");
        Assert.Equal(1, lost.Failed);
        Assert.Equal(2, (await GetAsync(path + "/tasks")).GetProperty("items").EnumerateArray().Count(static t => t.GetProperty("state").GetString() == "Succeeded"));
    }

    [Fact]
    public async Task T13_a_stopped_process_leaves_its_task_unreported_for_the_console_to_end_as_lost()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        var engine = new Recording
        {
            OnBuild = static async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new BuildResult(Digest);
        }
        };
        Start(engine);
        await UntilAsync(() => Task.FromResult(engine.BuildStarted), "the build");
        var (stop, run) = _running[0];
        await stop.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Running", await BuildStateAsync(path));
    }

    [Fact]
    public async Task T14_C1_no_secret_value_is_in_anything_the_operator_sends_and_a_failure_comes_with_its_code()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        var engine = new Recording { OnDeploy = static (instructions, _) => throw new EngineException("Operator.Engine.Failed", "could not log in with " + instructions.Secrets["Smtp__Password"]) };
        var spy = new Spy();
        Start(engine, _host.OperatorThrough(inner => { spy.InnerHandler = inner; return spy; }));
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Failed", "the failed deployment");
        var failed = await DeploymentAsync(path, deployment);
        Assert.Equal("Operator.Engine.Failed", failed.GetProperty("failureCode").GetString());
        Assert.Contains("<Smtp__Password>", failed.GetProperty("logTail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(spy.Bodies, static b => b.Contains("smtp-secret-value-0451", StringComparison.Ordinal));
        Assert.Contains(spy.Bodies, static b => b.Contains("logTail", StringComparison.Ordinal) && b.Contains("Smtp__Password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T15_A8_a_database_over_its_limit_is_made_read_only_and_writable_again_when_it_is_smaller()
    {
        _ = await ApplicationAsync("tickets");
        var databases = new FakeDatabases { Size = 6L * 1024 * 1024 * 1024 };
        Start(new Recording(), databases: databases);
        await UntilAsync(() => Task.FromResult(databases.ReadOnly), "the switch to read-only");

        databases.Size = 1024L * 1024 * 1024;
        await UntilAsync(() => Task.FromResult(!databases.ReadOnly), "the switch back");
    }

    [Fact]
    public async Task T15_a_database_whose_size_cannot_be_read_does_not_keep_the_report_from_the_console()
    {
        var path = await ApplicationAsync("tickets");
        Start(new Recording(), databases: new FakeDatabases { Fails = true });
        await UntilAsync(async () => (await GetAsync(path)).GetProperty("databaseBytes").ValueKind == JsonValueKind.Number, "the report with the engine's own size");
    }

    private sealed class FakeDatabases : IDatabases
    {
        public long Size { get; set; }

        public bool Fails { get; init; }

        public bool ReadOnly { get; private set; }

        public Task EnsureAsync(string application, string password, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<long?> SizeAsync(string application, CancellationToken cancellationToken) => Fails ? throw new InvalidOperationException("down") : Task.FromResult<long?>(Size);

        public Task<bool> SetReadOnlyAsync(string application, bool readOnly, CancellationToken cancellationToken)
        {
            var changed = ReadOnly != readOnly;
            ReadOnly = readOnly;
            return Task.FromResult(changed);
        }

        public Task<MigrationState> MigrationsAsync(string application, CancellationToken cancellationToken) => Task.FromResult(new MigrationState(null, 0));

        public Task DropAsync(string application, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task T5_an_engine_that_does_not_answer_what_runs_does_not_stop_the_heartbeats_of_a_task()
    {
        var path = await ApplicationAsync("tickets");
        var engine = new Recording { OnObserve = static async cancellationToken => { await Task.Delay(Timeout.Infinite, cancellationToken); return new EngineObservation([], 0); } };
        var deployment = await DeployAsync(path, "hello");
        Start(engine);
        await UntilAsync(async () => (await DeploymentAsync(path, deployment)).GetProperty("state").GetString() == "Succeeded", "the deployment although the observation hangs");
    }

    // Real time, shifted to the Console's clock: the Console refuses a report from the future (T12), and its test clock is two days back.
    private sealed class SkewedClock(TimeSpan skew) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + skew;
    }

    private sealed class FixedMemory : ServerMemory
    {
        public override (long Total, long Free) Read() => (8_000_000_000, 3_000_000_000);
    }

    // Fails the first calls that match: before the Console is reached, or (afterSending) after it answered, as if the answer had been lost.
    private sealed class Flaky(int failures, Func<HttpRequestMessage, bool> matches, bool afterSending = false) : DelegatingHandler
    {
        private int _failed;

        public int Failed => Math.Min(Volatile.Read(ref _failed), failures);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var fail = matches(request) && Interlocked.Increment(ref _failed) <= failures;
            if (fail && !afterSending)
            {
                throw new HttpRequestException("The Console is down.");
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (fail)
            {
                response.Dispose();
                throw new HttpRequestException("The answer was lost.");
            }

            return response;
        }
    }

    private sealed class Spy : DelegatingHandler
    {
        public ConcurrentQueue<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                Bodies.Enqueue(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Recording : IEngine
    {
        public Func<BuildInstructions, CancellationToken, Task<BuildResult>>? OnBuild { get; set; }

        public Func<DeployInstructions, RenderedDeployment, Task<DeployResult>>? OnDeploy { get; set; }

        public Func<CancellationToken, Task<EngineObservation>>? OnObserve { get; set; }

        public bool BuildStarted { get; private set; }

        public bool BuildCancelled { get; private set; }

        public bool DeployCalled { get; private set; }

        public string? BuiltNote { get; private set; }

        public RenderedDeployment? Rendered { get; private set; }

        public async Task<BuildResult> BuildAsync(BuildInstructions instructions, string sourceFolder, CancellationToken cancellationToken)
        {
            BuiltNote = await File.ReadAllTextAsync(Path.Combine(sourceFolder, "note.txt"), cancellationToken);
            BuildStarted = true;
            try
            {
                return OnBuild is null ? new BuildResult(Digest) : await OnBuild(instructions, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                BuildCancelled = true;
                throw;
            }
        }

        public Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken)
        {
            DeployCalled = true;
            Rendered = rendered;
            return OnDeploy is null ? Task.FromResult(new DeployResult(true, "20261215101720_Initial", false, 900)) : OnDeploy(instructions, rendered);
        }

        public Task StartAsync(ApplicationInstructions instructions, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(ApplicationInstructions instructions, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(RemoveInstructions instructions, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<EngineObservation> ObserveAsync(CancellationToken cancellationToken)
            => OnObserve is { } hang ? hang(cancellationToken) : Task.FromResult(new EngineObservation([new ReportedApplication("tickets", DeployCalled ? "Running" : "None", 4096, 64)], 512));
    }
}
