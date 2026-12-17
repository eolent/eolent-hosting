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
        Assert.Equal(["eolent-app/tickets-host:5", "eolent-app/tickets-host:5.0", "eolent-app/tickets-host:5.0.0", "eolent-app/tickets-host:latest", "eolent-app/tickets-web:latest"], _engine.Requests.Where(static r => r.Name == "execute DeleteImage").Select(static r => (string)r.Body["name"]!).ToArray());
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

    // Answers as the real engine did. Every request is recorded as "<group> <Request>" with its body.
    private sealed class StandIn : HttpMessageHandler
    {
        private readonly Dictionary<string, (bool Success, string Log, bool Never)> _updates = [];
        private readonly Dictionary<string, string> _requestOfUpdate = [];

        public List<(string Name, JsonObject Body)> Requests { get; } = [];

        public HashSet<string> Existing { get; } = [];

        public List<string> Images { get; } = [];

        public Dictionary<string, (string State, string Health, string Memory)[]> Stacks { get; } = [];

        public bool Down { get; set; }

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
                case "ListDockerImages":
                    return new JsonArray([.. Images.Select(static i => (JsonNode)new JsonObject { ["name"] = i })]);
                case "ListStacks":
                    return new JsonArray([.. Stacks.Keys.Select(static n => (JsonNode)new JsonObject { ["name"] = n })]);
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
