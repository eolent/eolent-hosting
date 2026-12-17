using System;
using System.Net.Http;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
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
}
