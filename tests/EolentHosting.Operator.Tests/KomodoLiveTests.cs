using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Engine.Komodo;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Tests;

/// <summary>
/// The adapter against a real engine, to see that the stand-in of the other tests answers as the engine does. It runs only when
/// <c>KOMODO_LIVE_URL</c>, <c>KOMODO_LIVE_TOKEN</c> (a login token), <c>KOMODO_LIVE_SOURCE</c> (a folder with a Dockerfile, as the engine's server sees it) and <c>KOMODO_LIVE_SERVER</c> are set, and otherwise passes at once.
/// The engine needs a server of that name and nothing of ours: the test makes the builder and the build itself.
/// </summary>
public sealed class KomodoLiveTests
{
    [Fact]
    public async Task B7b1_a_real_engine_builds_names_the_digest_and_prunes()
    {
        if (Environment.GetEnvironmentVariable("KOMODO_LIVE_URL") is not { Length: > 0 } url
            || Environment.GetEnvironmentVariable("KOMODO_LIVE_TOKEN") is not { Length: > 0 } token
            || Environment.GetEnvironmentVariable("KOMODO_LIVE_SOURCE") is not { Length: > 0 } source
            || Environment.GetEnvironmentVariable("KOMODO_LIVE_SERVER") is not { Length: > 0 } server)
        {
            return;
        }

        using var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", token);
        using var engine = new KomodoEngine(new KomodoClient(http, TimeProvider.System), new ServerProfile("livecheck"), new KomodoSettings { Server = server, Builder = "livecheck-builder", StackPrefix = "livecheck-" });

        var built = await engine.BuildAsync(new BuildInstructions("tickets", 3, Guid.NewGuid(), "ab", null), source, default);
        Assert.True(Names.IsDigest(built.HostImageDigest!), built.HostImageDigest);

        await engine.PruneAsync(new PruneInstructions("tickets", []), default);
        var seen = await engine.ObserveAsync(default);
        Assert.DoesNotContain(seen.Applications, static a => a.Application == "tickets");
    }

    [Fact]
    public async Task B7b2_a_real_engine_deploys_with_a_migration_step_and_puts_the_release_before_back()
    {
        if (Environment.GetEnvironmentVariable("KOMODO_LIVE_URL") is not { Length: > 0 } url
            || Environment.GetEnvironmentVariable("KOMODO_LIVE_TOKEN") is not { Length: > 0 } token
            || Environment.GetEnvironmentVariable("KOMODO_LIVE_SERVER") is not { Length: > 0 } server)
        {
            return;
        }

        using var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", token);
        var client = new KomodoClient(http, TimeProvider.System);
        var databases = new LiveDatabases();
        var ready = new Switch();
        using var engine = new KomodoEngine(client, new ServerProfile("livecheck"), new KomodoSettings { Server = server, StackPrefix = "livecheck-", ConfirmLimit = TimeSpan.FromSeconds(2), ConfirmInterval = TimeSpan.FromMilliseconds(200) }, databases, ready);

        const string File = "services:\n  host:\n    image: alpine:3.20\n    command: [\"sleep\", \"600\"]\n    environment:\n      \"A\": \"${A}\"\n  migrate:\n    image: alpine:3.20\n    command: [\"sh\", \"-c\", \"echo migrating $$A\"]\n    profiles: [\"migrate\"]\n    environment:\n      \"A\": \"${A}\"\n";
        var deploy = new DeployInstructions("live", 1, null, "sha256:" + new string('a', 64), null, "Single", "Oidc", 128, new Dictionary<string, string>(), new Dictionary<string, string> { [Names.DatabasePassword] = "pw" });
        try
        {
            ready.Value = true;
            var first = await engine.DeployAsync(deploy, new RenderedDeployment(File, new SortedDictionary<string, string> { ["A"] = "it's \"q\" $x \\ end" }), default);
            Assert.True(first.MigrationsApplied);

            // The second release does not become ready: the first is started again, as no migration came with it.
            ready.Value = false;
            databases.Changes = false;
            var failure = await Assert.ThrowsAsync<EngineException>(() => engine.DeployAsync(deploy with { Release = 2, PreviousRelease = 1 }, new RenderedDeployment(File, new SortedDictionary<string, string> { ["A"] = "second" }), default));
            Assert.Equal(KomodoEngine.NotReady, failure.Code);
            Assert.True(failure.Partial!.RestoredPrevious);
            Assert.Contains(("live", "Running"), (await engine.ObserveAsync(default)).Applications.Select(static a => (a.Application!, a.State!)));
        }
        finally
        {
            _ = await client.RunAsync("DestroyStack", new System.Text.Json.Nodes.JsonObject { ["stack"] = "livecheck-live" }, TimeSpan.FromMinutes(1), default);
            _ = await client.CallAsync("write", "DeleteStack", new System.Text.Json.Nodes.JsonObject { ["id"] = "livecheck-live" }, default);
        }
    }

    private sealed class Switch : EolentHosting.Operator.Engine.IReadiness
    {
        public bool Value { get; set; }

        public Task<bool> IsReadyAsync(string application, System.Threading.CancellationToken cancellationToken) => Task.FromResult(Value);
    }

    private sealed class LiveDatabases : EolentHosting.Operator.Databases.IDatabases
    {
        private int _reads;

        public bool Changes { get; set; } = true;

        public Task EnsureAsync(string application, string password, System.Threading.CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<long?> SizeAsync(string application, System.Threading.CancellationToken cancellationToken) => Task.FromResult<long?>(null);

        public Task<bool> SetReadOnlyAsync(string application, bool readOnly, System.Threading.CancellationToken cancellationToken) => Task.FromResult(false);

        // The first deployment changes the database (the second read differs from the first); later ones do not.
        public Task<EolentHosting.Operator.Databases.MigrationState> MigrationsAsync(string application, System.Threading.CancellationToken cancellationToken)
            => Task.FromResult(new EolentHosting.Operator.Databases.MigrationState("m", Changes && _reads++ % 2 == 1 ? 2 : 1));

        public Task DropAsync(string application, System.Threading.CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
