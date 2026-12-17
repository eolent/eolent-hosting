using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Engine.Komodo;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Tests;

/// <summary>The adapter against a stand-in for the engine that answers as the real one did (<c>docs/plans/komodo-wire.md</c>) and records every request (B7b1).</summary>
public sealed class KomodoEngineTests : IDisposable
{
    private const string Digest = "sha256:640b315c166f362cf39c01a0b6e197313361b3fab85063d51b118aef96e44f3c";
    private const string BuildLog = "#6 exporting manifest sha256:4631a481868d2ebb3a4dd82db4a7e24954168efde6e7e130e3bea49feb208252 done\n#6 exporting manifest list " + Digest + " done\n";

    private readonly StandIn _engine = new();
    private readonly KomodoEngine _adapter;

    public KomodoEngineTests()
    {
        var http = new HttpClient(_engine) { BaseAddress = new Uri("http://engine.test/") };
        _adapter = new KomodoEngine(new KomodoClient(http, TimeProvider.System) { PollInterval = TimeSpan.FromMilliseconds(5) }, new ServerProfile(), new KomodoSettings { BuildLimit = TimeSpan.FromSeconds(2), BuildArguments = ["--builder", "uploads", "--load"] });
    }

    public void Dispose()
    {
        _adapter.Dispose();
        _engine.Dispose();
    }

    private static BuildInstructions Build(bool web = false) => new("tickets", 7, Guid.NewGuid(), "ab", web ? new WebSettings(null, null, null) : null);

    [Fact]
    public async Task T14_an_image_for_one_platform_is_named_by_its_manifest_line_the_first_real_build_printed_no_list()
    {
        _engine.Update("RunBuild", success: true, "#20 exporting to oci image format\n#20 exporting manifest " + Digest + "\n#20 exporting manifest " + Digest + " 0.0s done\n#20 exporting config sha256:7c180267f27b81f3f49ddd06ffe358efa3b65501ef3028e4afac59f535b073c4 0.1s done\n");
        var result = await _adapter.BuildAsync(Build(), "/work/builds/1/src", default);
        Assert.Equal(Digest, result.HostImageDigest);
    }

    [Fact]
    public async Task T14_a_build_asks_the_engine_as_the_wire_notes_say_and_returns_the_digest_of_the_log()
    {
        _engine.Update("RunBuild", success: true, BuildLog);
        var result = await _adapter.BuildAsync(Build(), "/work/builds/1/src", default);
        Assert.Equal(Digest, result.HostImageDigest);
        Assert.Null(result.WebImageDigest);

        Assert.Equal(["read ListBuilders", "write CreateBuilder", "read ListBuilds", "write CreateBuild", "execute RunBuild", "read GetUpdate"], _engine.Requests.Select(static r => r.Name).ToArray());
        var create = _engine.Requests.Single(static r => r.Name == "write CreateBuild").Body;
        Assert.Equal("app-tickets-host", (string?)create["name"]);
        var config = create["config"]!;
        Assert.Equal("/work/builds/1/src", (string?)config["build_path"]);
        Assert.Equal("eolent-app/tickets-host", (string?)config["image_name"]);
        Assert.Equal(7, (int?)config["version"]!["major"]);
        Assert.False((bool?)config["auto_increment_version"]);
        Assert.True((bool?)config["files_on_host"]);
        Assert.True((bool?)config["skip_secret_interp"]);
        Assert.Equal(["--builder", "uploads", "--load"], config["extra_args"]!.AsArray().Select(static a => (string)a!).ToArray());
        Assert.Equal("app-tickets-host", (string?)_engine.Requests.Single(static r => r.Name == "execute RunBuild").Body["build"]);
    }

    [Fact]
    public async Task T14_skip_secret_interp_is_on_in_every_build_the_adapter_makes_and_an_existing_build_is_updated()
    {
        _engine.Existing.Add("app-tickets-host");
        _engine.Existing.Add("app-tickets-web");
        _engine.Update("RunBuild", success: true, BuildLog);
        var result = await _adapter.BuildAsync(Build(web: true), "/work/builds/1/src", default);
        Assert.Equal(Digest, result.WebImageDigest);
        var updates = _engine.Requests.Where(static r => r.Name == "write UpdateBuild").ToList();
        Assert.Equal(2, updates.Count);
        Assert.All(updates, static u => Assert.True((bool?)u.Body["config"]!["skip_secret_interp"]));
        Assert.Equal("/work/builds/1/src/web", (string?)updates[1].Body["config"]!["build_path"]);
    }

    [Fact]
    public async Task R2_a_failed_build_carries_the_compilers_output()
    {
        _engine.Update("RunBuild", success: false, "error CS1002: ; expected\n");
        var failure = await Assert.ThrowsAsync<EngineException>(() => _adapter.BuildAsync(Build(), "/work/x", default));
        Assert.Equal(EngineException.DefaultCode, failure.Code);
        Assert.Contains("error CS1002", failure.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T14_a_log_without_a_digest_is_a_failure_and_never_a_guess()
    {
        _engine.Update("RunBuild", success: true, "#6 writing image sha256:aaaa done\n");
        var failure = await Assert.ThrowsAsync<EngineException>(() => _adapter.BuildAsync(Build(), "/work/x", default));
        Assert.Contains("digest", failure.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R1_a_build_over_its_time_is_cancelled_at_the_engine_and_has_its_own_code()
    {
        _engine.NeverComplete("RunBuild");
        var failure = await Assert.ThrowsAsync<EngineException>(() => _adapter.BuildAsync(Build(), "/work/x", default));
        Assert.Equal(KomodoEngine.TimedOut, failure.Code);
        Assert.Contains("execute CancelBuild", _engine.Requests.Select(static r => r.Name));
    }

    [Fact]
    public async Task D8_a_cancel_stops_the_build_at_the_engine_too()
    {
        _engine.NeverComplete("RunBuild");
        using var stop = new CancellationTokenSource();
        var running = _adapter.BuildAsync(Build(), "/work/x", stop.Token);
        while (!_engine.Requests.Any(static r => r.Name == "execute RunBuild"))
        {
            await Task.Delay(5);
        }

        await stop.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Contains("execute CancelBuild", _engine.Requests.Select(static r => r.Name));
    }

    [Fact]
    public async Task A4_start_and_stop_are_the_engines_start_and_stop_of_the_stack()
    {
        _engine.Update("StartStack", success: true, string.Empty);
        _engine.Update("StopStack", success: true, string.Empty);
        await _adapter.StartAsync(new ApplicationInstructions("tickets", 3), default);
        await _adapter.StopAsync(new ApplicationInstructions("tickets", 3), default);
        Assert.Equal(["app-tickets", "app-tickets"], _engine.Requests.Where(static r => r.Name is "execute StartStack" or "execute StopStack").Select(static r => (string)r.Body["stack"]!).ToArray());
    }

    [Fact]
    public async Task A4_a_stop_that_the_engine_refuses_is_a_failure_with_its_log()
    {
        _engine.Update("StopStack", success: false, "no such stack");
        var failure = await Assert.ThrowsAsync<EngineException>(() => _adapter.StopAsync(new ApplicationInstructions("tickets", 3), default));
        Assert.Contains("no such stack", failure.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R4_prune_removes_the_images_of_this_application_that_no_kept_release_needs_and_nothing_else()
    {
        _engine.Images.AddRange(["eolent-app/tickets-host:5", "eolent-app/tickets-host:5.0", "eolent-app/tickets-host:6.0.0", "eolent-app/tickets-web:6", "eolent-app/tickets-host:latest", "eolent-app/other-host:5", "eolent-app/tickets-admin-host:5", "eolent-app/tickets-admin-web:latest", "postgres:18", "eolent-app/tickets-host@sha256:abc"]);
        _engine.Update("DeleteImage", success: true, string.Empty);
        await _adapter.PruneAsync(new PruneInstructions("tickets", [6]), default);
        Assert.Equal(["eolent-app/tickets-host:5", "eolent-app/tickets-host:5.0", "eolent-app/tickets-host:latest"], _engine.Requests.Where(static r => r.Name == "execute DeleteImage").Select(static r => (string)r.Body["name"]!).ToArray());
    }

    [Fact]
    public async Task R4_an_image_with_several_tags_is_judged_tag_by_tag_the_way_the_first_real_server_listed_it()
    {
        _engine.ImageTags.Add(["eolent-app/tickets-host:8", "eolent-app/tickets-host:8.0", "eolent-app/tickets-host:9", "eolent-app/tickets-host:9.0.0"]);
        _engine.Update("DeleteImage", success: true, string.Empty);
        await _adapter.PruneAsync(new PruneInstructions("tickets", [9]), default);
        Assert.Equal(["eolent-app/tickets-host:8", "eolent-app/tickets-host:8.0"], _engine.Requests.Where(static r => r.Name == "execute DeleteImage").Select(static r => (string)r.Body["name"]!).ToArray());
    }

    [Fact]
    public async Task A5_removing_takes_the_stack_its_volumes_every_image_and_the_database_and_nothing_of_another_application()
    {
        var databases = new Databases();
        var engine = Engine(databases, new Ready(true));
        _engine.Stacks["app-tickets"] = [("running", "healthy", "1MiB / 64MiB")];
        _engine.Stacks["app-tickets-admin"] = [("running", "healthy", "1MiB / 64MiB")];
        _engine.Volumes.AddRange(["app-tickets_keys", "app-tickets_uploads", "app-tickets-admin_keys", "unrelated"]);
        _engine.Images.AddRange(["eolent-app/tickets-host:5", "eolent-app/tickets-host:6.0.0", "eolent-app/tickets-host:latest", "eolent-app/tickets-web:6", "eolent-app/tickets-admin-host:5"]);
        _engine.Volumes.Add("eolent-tickets-keys");
        _engine.Volumes.Add("eolent-tickets-admin-keys");
        foreach (var request in new[] { "DestroyStack", "DeleteVolume", "DeleteImage" })
        {
            _engine.Update(request, success: true, string.Empty);
        }

        await engine.RemoveAsync(new RemoveInstructions("tickets"), default);

        Assert.Equal(["tickets"], databases.Dropped);
        Assert.Equal(["app-tickets"], _engine.Requests.Where(static r => r.Name == "execute DestroyStack").Select(static r => (string)r.Body["stack"]!).ToArray());
        Assert.Equal(["app-tickets_keys", "app-tickets_uploads", "eolent-tickets-keys"], _engine.Requests.Where(static r => r.Name == "execute DeleteVolume").Select(static r => (string)r.Body["name"]!).ToArray());
        Assert.Equal(["app-tickets"], _engine.Requests.Where(static r => r.Name == "write DeleteStack").Select(static r => (string)r.Body["id"]!).ToArray());
        Assert.DoesNotContain(_engine.Requests.Where(static r => r.Name == "execute DeleteImage"), static r => ((string)r.Body["name"]!).Contains("admin", StringComparison.Ordinal));
        Assert.Contains("eolent-app/tickets-host:6.0.0", _engine.Requests.Where(static r => r.Name == "execute DeleteImage").Select(static r => (string)r.Body["name"]!));
        Assert.Contains("app-tickets-admin", _engine.Stacks.Keys);
    }

    [Fact]
    public async Task A5_removing_what_is_gone_already_is_no_failure_and_a_name_that_is_not_a_short_name_is_refused()
    {
        var databases = new Databases();
        var engine = Engine(databases, new Ready(true));
        await engine.RemoveAsync(new RemoveInstructions("never-deployed"), default);
        Assert.Equal(["never-deployed"], databases.Dropped);
        Assert.DoesNotContain(_engine.Requests, static r => r.Name == "execute DestroyStack");

        _ = await Assert.ThrowsAsync<EngineException>(() => engine.RemoveAsync(new RemoveInstructions("Bad Name"), default));
        _ = await Assert.ThrowsAsync<EngineException>(() => _adapter.RemoveAsync(new RemoveInstructions("tickets"), default));
    }

    [Fact]
    public async Task T10_what_runs_is_observed_per_application_with_the_sum_of_the_limits()
    {
        _engine.Stacks["app-tickets"] = [("running", "healthy", "1.7MiB / 64MiB"), ("running", "none", "20MiB / 512MiB")];
        _engine.Stacks["app-news"] = [("exited", "none", "0B / 512MiB")];
        _engine.Stacks["app-new"] = [];
        _engine.Stacks["console"] = [("running", "none", "1MiB / 1GiB")];
        var seen = await _adapter.ObserveAsync(default);
        Assert.Equal([("tickets", "Running"), ("news", "Stopped"), ("new", "None")], seen.Applications.Select(static a => (a.Application!, a.State!)).ToArray());
        Assert.Equal(64 + 512 + 512, seen.LimitsMegabytes);
    }

    [Theory]
    [InlineData("1.7MiB / 64MiB", 64)]
    [InlineData("1GiB / 2GiB", 2048)]
    [InlineData("0B / 512MiB", 512)]
    [InlineData("nonsense", 0)]
    [InlineData("1MiB / many", 0)]
    public void T10_the_memory_limit_is_read_from_the_engines_text(string text, long expected) => Assert.Equal(expected, KomodoEngine.LimitMegabytes(text));

    [Fact]
    public async Task T13_an_engine_that_cannot_be_reached_is_a_failure_with_a_text_and_no_secret()
    {
        _engine.Down = true;
        var failure = await Assert.ThrowsAsync<KomodoException>(() => _adapter.ObserveAsync(default));
        Assert.Contains("could not be reached", failure.Message, StringComparison.Ordinal);
    }

    // ----- the deployment (B7b2) -----

    private sealed class Databases : EolentHosting.Operator.Databases.IDatabases
    {
        public Queue<EolentHosting.Operator.Databases.MigrationState> States { get; } = new();

        public string? Password { get; private set; }

        public Task EnsureAsync(string application, string password, CancellationToken cancellationToken)
        {
            Password = password;
            return Task.CompletedTask;
        }

        public Task<long?> SizeAsync(string application, CancellationToken cancellationToken) => Task.FromResult<long?>(null);

        public Task<bool> SetReadOnlyAsync(string application, bool readOnly, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<EolentHosting.Operator.Databases.MigrationState> MigrationsAsync(string application, CancellationToken cancellationToken) => Task.FromResult(States.Count > 1 ? States.Dequeue() : States.Peek());

        public List<string> Dropped { get; } = [];

        public Task DropAsync(string application, CancellationToken cancellationToken)
        {
            Dropped.Add(application);
            return Task.CompletedTask;
        }
    }

    private sealed class Ready(params bool[] answers) : IReadiness
    {
        private readonly Queue<bool> _answers = new(answers);

        public Task<bool> IsReadyAsync(string application, CancellationToken cancellationToken) => Task.FromResult(_answers.Count > 1 ? _answers.Dequeue() : _answers.Peek());
    }

    private static DeployInstructions Deploy(int? previous = null) => new("tickets", 7, previous, Digest, null, "Single", "Oidc", 512, new Dictionary<string, string>(), new Dictionary<string, string> { [Names.DatabasePassword] = "the-db-password" });

    private static RenderedDeployment Rendered(string file = "services: {}\n", string value = "v") => new(file, new SortedDictionary<string, string> { ["A"] = value });

    private KomodoEngine Engine(Databases databases, IReadiness readiness)
        => new(new KomodoClient(new HttpClient(_engine) { BaseAddress = new Uri("http://engine.test/") }, TimeProvider.System) { PollInterval = TimeSpan.FromMilliseconds(5) }, new ServerProfile(), new KomodoSettings { ConfirmLimit = TimeSpan.FromMilliseconds(300), ConfirmInterval = TimeSpan.FromMilliseconds(10) }, databases, readiness);

    private static EolentHosting.Operator.Databases.MigrationState State(string? latest, long count) => new(latest, count);

    [Fact]
    public async Task D3_D5_a_release_is_migrated_started_and_confirmed_by_the_host_and_says_what_the_migration_did()
    {
        var databases = new Databases();
        databases.States.Enqueue(State("20261001_A", 1));
        databases.States.Enqueue(State("20261101_B", 2));
        _engine.Update("RunStackService", success: true, "migrated");
        _engine.Update("DeployStack", success: true, string.Empty);
        using var engine = Engine(databases, new Ready(false, false, true));

        var result = await engine.DeployAsync(Deploy(), Rendered("services:\n  host: {}\n", "it's \"x\" $y"), default);
        Assert.Equal(new DeployResult(true, "20261101_B", false, result.InterruptionMilliseconds), result);
        Assert.NotNull(result.InterruptionMilliseconds);
        Assert.Equal("the-db-password", databases.Password);

        // The order of the calls is the order of D3: the file, then the migration step on its own, then the start.
        var names = _engine.Requests.Select(static r => r.Name).ToList();
        Assert.True(names.IndexOf("write CreateStack") < names.IndexOf("execute RunStackService"));
        Assert.True(names.IndexOf("execute RunStackService") < names.IndexOf("execute DeployStack"));
        var migrate = _engine.Requests.Single(static r => r.Name == "execute RunStackService").Body;
        Assert.Equal("migrate", (string?)migrate["service"]);
        Assert.Equal("app-tickets", (string?)migrate["stack"]);
        var create = _engine.Requests.Single(static r => r.Name == "write CreateStack").Body["config"]!;
        Assert.True((bool?)create["skip_secret_interp"]);
        Assert.Equal("A=\"it's \\\"x\\\" $$y\"\n", (string?)create["environment"]);
    }

    [Fact]
    public async Task D5_a_migration_that_was_not_needed_says_so()
    {
        var databases = new Databases();
        databases.States.Enqueue(State("20261101_B", 2));
        _engine.Update("RunStackService", success: true, string.Empty);
        _engine.Update("DeployStack", success: true, string.Empty);
        using var engine = Engine(databases, new Ready(true));
        Assert.False((await engine.DeployAsync(Deploy(), Rendered(), default)).MigrationsApplied);
    }

    [Fact]
    public async Task D4_a_failing_migration_stops_the_deployment_before_anything_is_started_and_puts_the_old_file_back()
    {
        var databases = new Databases();
        databases.States.Enqueue(State("20261001_A", 1));
        _engine.Configs["app-tickets"] = ("old-file", "OLD='1'\n");
        _engine.Update("RunStackService", success: false, "relation exists");
        using var engine = Engine(databases, new Ready(true));

        var failure = await Assert.ThrowsAsync<EngineException>(() => engine.DeployAsync(Deploy(previous: 6), Rendered(), default));
        Assert.Equal(KomodoEngine.MigrationFailed, failure.Code);
        Assert.Contains("relation exists", failure.Log, StringComparison.Ordinal);
        Assert.False(failure.Partial!.MigrationsApplied);
        Assert.DoesNotContain("execute DeployStack", _engine.Requests.Select(static r => r.Name));
        Assert.Equal(("old-file", "OLD='1'\n"), _engine.Configs["app-tickets"]);
    }

    [Fact]
    public async Task D5_a_host_that_is_not_ready_and_no_migration_means_the_release_before_is_started_again()
    {
        var databases = new Databases();
        databases.States.Enqueue(State("20261001_A", 1));
        _engine.Configs["app-tickets"] = ("old-file", "OLD='1'\n");
        _engine.Update("RunStackService", success: true, string.Empty);
        _engine.Update("DeployStack", success: true, string.Empty);
        using var engine = Engine(databases, new Ready(false));

        var failure = await Assert.ThrowsAsync<EngineException>(() => engine.DeployAsync(Deploy(previous: 6), Rendered("new-file"), default));
        Assert.Equal(KomodoEngine.NotReady, failure.Code);
        Assert.True(failure.Partial!.RestoredPrevious);
        Assert.Equal(("old-file", "OLD='1'\n"), _engine.Configs["app-tickets"]);
        Assert.Equal(2, _engine.Requests.Count(static r => r.Name == "execute DeployStack"));
    }

    [Fact]
    public async Task D5_a_host_that_is_not_ready_after_a_migration_is_not_guessed_about()
    {
        var databases = new Databases();
        databases.States.Enqueue(State("20261001_A", 1));
        databases.States.Enqueue(State("20261101_B", 2));
        _engine.Configs["app-tickets"] = ("old-file", "OLD='1'\n");
        _engine.Update("RunStackService", success: true, string.Empty);
        _engine.Update("DeployStack", success: true, string.Empty);
        using var engine = Engine(databases, new Ready(false));

        var failure = await Assert.ThrowsAsync<EngineException>(() => engine.DeployAsync(Deploy(previous: 6), Rendered("new-file"), default));
        Assert.False(failure.Partial!.RestoredPrevious);
        Assert.True(failure.Partial.MigrationsApplied);
        Assert.Equal("new-file", _engine.Configs["app-tickets"].File);
        Assert.Equal(1, _engine.Requests.Count(static r => r.Name == "execute DeployStack"));
    }

    [Fact]
    public async Task C1_a_value_the_engine_would_cut_is_refused_before_anything_is_sent_and_the_message_has_no_value()
    {
        var databases = new Databases();
        databases.States.Enqueue(State(null, 0));
        using var engine = Engine(databases, new Ready(true));
        var failure = await Assert.ThrowsAsync<EngineException>(() => engine.DeployAsync(Deploy(), Rendered(value: "pass #word"), default));
        Assert.Equal(EnvironmentFile.Refused, failure.Code);
        Assert.DoesNotContain("pass", failure.Log, StringComparison.Ordinal);
        Assert.Empty(_engine.Requests);
    }

    [Fact]
    public async Task D3_without_a_database_or_a_way_to_ask_the_host_a_deployment_is_not_configured()
    {
        var failure = await Assert.ThrowsAsync<EngineException>(() => _adapter.DeployAsync(Deploy(), Rendered(), default));
        Assert.Equal(NoEngine.Code, failure.Code);
    }

    [Theory]
    [InlineData("plain", "A='plain'\n")]
    [InlineData("a b", "A='a b'\n")]
    [InlineData("x\"y", "A='x\"y'\n")]
    [InlineData("$HOME ${X}", "A='$HOME ${X}'\n")]
    [InlineData("it's", "A=\"it's\"\n")]
    [InlineData("it's \\ \"q\" $x", "A=\"it's \\\\ \\\"q\\\" $$x\"\n")]
    [InlineData("https://x/a?b=c#frag", "A='https://x/a?b=c#frag'\n")]
    public void C1_values_are_written_as_the_environment_file_of_the_engine_reads_them(string value, string expected)
        => Assert.Equal(expected, EnvironmentFile.Write(new Dictionary<string, string> { ["A"] = value }));

    [Theory]
    [InlineData("a #b")]
    [InlineData("a\t#b")]
    [InlineData("it's #b")]
    [InlineData("a\nB=c")]
    [InlineData("a\rB=c")]
    public void C1_a_white_space_before_a_hash_is_refused(string value)
        => Assert.Equal(EnvironmentFile.Refused, Assert.Throws<EngineException>(() => EnvironmentFile.Write(new Dictionary<string, string> { ["A"] = value })).Code);

    [Fact]
    public void C1_a_name_that_is_not_a_variable_name_is_refused()
        => Assert.Equal(EnvironmentFile.Refused, Assert.Throws<EngineException>(() => EnvironmentFile.Write(new Dictionary<string, string> { ["A B"] = "x" })).Code);

    // Answers as the real engine did. Every request is recorded as "<group> <Request>" with its body.
    private sealed class StandIn : HttpMessageHandler
    {
        private readonly Dictionary<string, (bool Success, string Log, bool Never)> _updates = [];
        private readonly Dictionary<string, string> _requestOfUpdate = [];

        public List<(string Name, JsonObject Body)> Requests { get; } = [];

        public HashSet<string> Existing { get; } = [];

        public List<string> Images { get; } = [];

        public List<string[]> ImageTags { get; } = [];

        public List<string> Volumes { get; } = [];

        public Dictionary<string, (string State, string Health, string Memory)[]> Stacks { get; } = [];

        public bool Down { get; set; }

        public Dictionary<string, (string File, string Environment)> Configs { get; } = [];

        public void Update(string request, bool success, string log) => _updates[request] = (success, log, false);

        public void NeverComplete(string request) => _updates[request] = (false, string.Empty, true);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
            {
                throw new HttpRequestException("refused");
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            var path = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            var name = $"{path[0]} {path[1]}";
            var body = (JsonObject)JsonNode.Parse(request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult())!;
            lock (Requests)
            {
                Requests.Add((name, body));
            }

            var answer = Answer(path[0], path[1], body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") });
        }

        private JsonNode Answer(string group, string request, JsonObject body)
        {
            switch (request)
            {
                case "ListBuilders":
                    return new JsonArray();
                case "ListBuilds":
                    return new JsonArray([.. Existing.Select(static n => (JsonNode)new JsonObject { ["name"] = n })]);
                case "CreateBuilder" or "CreateBuild" or "UpdateBuild":
                    return new JsonObject { ["name"] = "x" };
                case "CreateStack" or "UpdateStack":
                    var key = (string)(body["name"] ?? body["id"])!;
                    Configs[key] = ((string)body["config"]!["file_contents"]!, (string)body["config"]!["environment"]!);
                    return new JsonObject { ["name"] = key };
                case "GetStack":
                    var known = Configs[(string)body["stack"]!];
                    return new JsonObject { ["config"] = new JsonObject { ["file_contents"] = known.File, ["environment"] = known.Environment } };
                case "ListDockerVolumes":
                    return new JsonArray([.. Volumes.Select(static v => (JsonNode)new JsonObject { ["name"] = v })]);
                case "DeleteStack":
                    _ = Configs.Remove((string)body["id"]!);
                    _ = Stacks.Remove((string)body["id"]!);
                    return new JsonObject { ["name"] = (string)body["id"]! };
                case "ListDockerImages":
                    return new JsonArray([.. Images.Select(static i => (JsonNode)new JsonObject { ["name"] = i, ["tags"] = new JsonArray(i) }), .. ImageTags.Select(static t => (JsonNode)new JsonObject { ["name"] = t[0], ["tags"] = new JsonArray([.. t.Select(static x => (JsonNode)JsonValue.Create(x)!)]) })]);
                case "ListStacks":
                    return new JsonArray([.. Stacks.Keys.Concat(Configs.Keys).Distinct().Select(static n => (JsonNode)new JsonObject { ["name"] = n })]);
                case "ListStackServices":
                    return new JsonArray([.. Stacks[(string)body["stack"]!].Select(static c => (JsonNode)new JsonObject
                    {
                        ["service"] = "host",
                        ["container"] = new JsonObject { ["state"] = c.State, ["health"] = c.Health, ["stats"] = new JsonObject { ["mem_usage"] = c.Memory } },
                    })]);
                case "GetUpdate":
                    var id = (string)body["id"]!;
                    var (success, log, never) = _updates[_requestOfUpdate[id]];
                    return never
                        ? new JsonObject { ["status"] = "InProgress", ["success"] = true, ["logs"] = new JsonArray() }
                        : new JsonObject { ["status"] = "Complete", ["success"] = success, ["logs"] = new JsonArray(new JsonObject { ["stage"] = "Docker Build", ["success"] = success, ["stdout"] = log, ["stderr"] = string.Empty }) };
                default:
                    Assert.Equal("execute", group);
                    var updateId = Guid.NewGuid().ToString("N");
                    _requestOfUpdate[updateId] = request;
                    return new JsonObject { ["_id"] = new JsonObject { ["$oid"] = updateId }, ["status"] = "InProgress" };
            }
        }
    }
}
