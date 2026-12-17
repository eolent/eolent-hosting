using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Engine.Komodo;

/// <summary>What the adapter needs to know about its engine and its server. All of it comes from the operator's own configuration.</summary>
public sealed record KomodoSettings
{
    /// <summary>The name of the server in the engine.</summary>
    public string Server { get; init; } = "local";

    /// <summary>The name of the builder in the engine; made when it is not there.</summary>
    public string Builder { get; init; } = "uploads";

    /// <summary>The name that every stack starts with, before the short name.</summary>
    public string StackPrefix { get; init; } = "app-";

    /// <summary>The longest a build may take (R1).</summary>
    public TimeSpan BuildLimit { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>The longest a stack's start, stop or removal may take.</summary>
    public TimeSpan ChangeLimit { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Further arguments of the build tool, for example <c>--builder</c> and <c>--load</c> for the builder of its own with its limits (the trial).</summary>
    public IReadOnlyList<string> BuildArguments { get; init; } = [];

    /// <summary>The Dockerfile of the host in the folder of the source (U7 puts the system's own there).</summary>
    public string HostDockerfile { get; init; } = "Dockerfile";

    /// <summary>The folder of the web project in the source, and its Dockerfile in it.</summary>
    public (string Folder, string Dockerfile) Web { get; init; } = ("web", "Dockerfile");
}

/// <summary>
/// <see cref="IEngine"/> over the engine's HTTP API (<c>docs/plans/komodo-wire.md</c>): the first half, build, start, stop, prune and observe. The deployment is the next step.
/// The source folder must be at the same path for the engine's server as for the operator (the process and the engine's agent share the folder).
/// </summary>
public sealed partial class KomodoEngine(KomodoClient client, ServerProfile profile, KomodoSettings settings) : IEngine, IDisposable
{
    /// <summary>The failure code of a build that took longer than its limit.</summary>
    public const string TimedOut = "Operator.Engine.TimedOut";

    private readonly SemaphoreSlim _oneBuild = new(1, 1);

    /// <inheritdoc/>
    public void Dispose() => _oneBuild.Dispose();

    /// <inheritdoc/>
    public async Task<BuildResult> BuildAsync(BuildInstructions instructions, string sourceFolder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        var root = System.IO.Path.GetFullPath(sourceFolder);

        // One build at a time (R1).
        await _oneBuild.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureBuilderAsync(cancellationToken).ConfigureAwait(false);
            var host = await BuildOneAsync(instructions, "host", root, settings.HostDockerfile, cancellationToken).ConfigureAwait(false);
            string? web = null;
            if (instructions.Web is not null)
            {
                web = await BuildOneAsync(instructions, "web", System.IO.Path.Combine(root, settings.Web.Folder), settings.Web.Dockerfile, cancellationToken).ConfigureAwait(false);
            }

            return new BuildResult(host, web);
        }
        finally
        {
            _ = _oneBuild.Release();
        }
    }

    /// <inheritdoc/>
    public Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken)
        => throw new EngineException(NoEngine.Code, "Deploying is not part of this engine yet.");

    /// <inheritdoc/>
    public async Task StartAsync(ApplicationInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        await ChangeAsync("StartStack", instructions.Application, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task StopAsync(ApplicationInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        await ChangeAsync("StopStack", instructions.Application, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        var repository = $"{profile.ImageRepositoryPrefix}/{instructions.Application}-";
        var keep = instructions.KeepReleases.ToHashSet();
        var images = await client.CallAsync("read", "ListDockerImages", new JsonObject { ["server"] = settings.Server }, cancellationToken).ConfigureAwait(false) as JsonArray ?? [];

        // The engine lists one name for an image that has several tags, so the tags are not read from the list: the releases that it names are, and each of them goes with all three tags the build gave it, and :latest.
        var doomed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in images.Select(static i => i?["name"]?.GetValue<string>()).OfType<string>())
        {
            // Our images are <prefix>/<application>-host|web:<release>[.minor.patch] and :latest; anything else is not ours to remove.
            // The kind must follow the application's name at once: the images of "shop-admin" begin with "shop-" too.
            if (!name.StartsWith(repository, StringComparison.Ordinal)
                || !(name[repository.Length..].StartsWith("host:", StringComparison.Ordinal) || name[repository.Length..].StartsWith("web:", StringComparison.Ordinal))
                || name.Contains('@', StringComparison.Ordinal)
                || TagOf(name) is not { } tag)
            {
                continue;
            }

            var image = name[..^(tag.Length + 1)];
            _ = doomed.Add($"{image}:latest");
            if (ReleaseOf(tag) is { } release && !keep.Contains(release))
            {
                foreach (var suffix in new[] { string.Empty, ".0", ".0.0" })
                {
                    _ = doomed.Add($"{image}:{release.ToString(CultureInfo.InvariantCulture)}{suffix}");
                }
            }
        }

        foreach (var name in doomed)
        {
            // A tag that is gone already, or an image that a container still uses, does not fail the clean-up: the next run tries again.
            try
            {
                _ = await client.RunAsync("DeleteImage", new JsonObject { ["server"] = settings.Server, ["name"] = name }, settings.ChangeLimit, cancellationToken).ConfigureAwait(false);
            }
            catch (KomodoException)
            {
                // The engine answered with an error for this tag (it may be gone already): the rest of the tags go on.
            }
        }
    }

    /// <inheritdoc/>
    public async Task<EngineObservation> ObserveAsync(CancellationToken cancellationToken)
    {
        var stacks = await client.CallAsync("read", "ListStacks", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        var applications = new List<ReportedApplication>();
        var limits = 0L;
        foreach (var name in stacks.Select(static s => s?["name"]?.GetValue<string>()).OfType<string>().Where(n => n.StartsWith(settings.StackPrefix, StringComparison.Ordinal)))
        {
            var services = await client.CallAsync("read", "ListStackServices", new JsonObject { ["stack"] = name }, cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
            var containers = services.Select(static s => s?["container"]).Where(static c => c is not null).ToList();
            limits += containers.Sum(static c => LimitMegabytes(c?["stats"]?["mem_usage"]?.GetValue<string>()));
            applications.Add(new ReportedApplication(name[settings.StackPrefix.Length..], StateOf(containers)));
        }

        return new EngineObservation(applications, (int)Math.Min(limits, int.MaxValue));
    }

    /// <summary>The observed state (PRD, section 5) of an application from its containers.</summary>
    /// <param name="containers">The containers, each with <c>state</c> and <c>health</c>.</param>
    public static string StateOf(IReadOnlyList<JsonNode?> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        if (containers.Count == 0)
        {
            return "None";
        }

        var states = containers.Select(static c => c?["state"]?.GetValue<string>() ?? string.Empty).ToList();
        if (states.All(static s => s == "running"))
        {
            return containers.Any(static c => c?["health"]?.GetValue<string>() == "unhealthy") ? "Unhealthy" : containers.Any(static c => c?["health"]?.GetValue<string>() == "starting") ? "Starting" : "Running";
        }

        if (states.All(static s => s is "exited" or "dead"))
        {
            return "Stopped";
        }

        return states.Any(static s => s is "created" or "restarting") ? "Starting" : "Unknown";
    }

    /// <summary>The memory limit in megabytes from a line such as <c>1.7MiB / 64MiB</c>; 0 when it cannot be read.</summary>
    /// <param name="usage">The text of the engine.</param>
    public static long LimitMegabytes(string? usage)
    {
        if (usage is null || usage.Split('/') is not [_, var limit] || LimitPattern().Match(limit.Trim()) is not { Success: true } match)
        {
            return 0;
        }

        var value = double.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
        return (long)Math.Round(match.Groups["u"].Value switch
        {
            "KiB" or "kB" or "KB" => value / 1024,
            "MiB" or "MB" => value,
            "GiB" or "GB" => value * 1024,
            _ => 0,
        });
    }

    private static string? TagOf(string image) => image.LastIndexOf(':') is var at and > 0 ? image[(at + 1)..] : null;

    private static int? ReleaseOf(string tag) => tag.Split('.')[0] is var first && int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var release) ? release : null;

    private async Task ChangeAsync(string request, string application, CancellationToken cancellationToken)
    {
        var outcome = await client.RunAsync(request, new JsonObject { ["stack"] = settings.StackPrefix + application }, settings.ChangeLimit, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            throw new EngineException(EngineException.DefaultCode, outcome.Text);
        }
    }

    private async Task EnsureBuilderAsync(CancellationToken cancellationToken)
    {
        var builders = await client.CallAsync("read", "ListBuilders", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        if (builders.Any(b => b?["name"]?.GetValue<string>() == settings.Builder))
        {
            return;
        }

        _ = await client.CallAsync("write", "CreateBuilder", new JsonObject
        {
            ["name"] = settings.Builder,
            ["config"] = new JsonObject { ["type"] = "Server", ["params"] = new JsonObject { ["server_id"] = settings.Server } },
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> BuildOneAsync(BuildInstructions instructions, string part, string folder, string dockerfile, CancellationToken cancellationToken)
    {
        var name = $"{settings.StackPrefix}{instructions.Application}-{part}";
        var config = new JsonObject
        {
            ["builder_id"] = settings.Builder,
            ["files_on_host"] = true,
            ["build_path"] = folder,
            ["dockerfile_path"] = dockerfile,
            ["image_name"] = $"{profile.ImageRepositoryPrefix}/{instructions.Application}-{part}",
            ["auto_increment_version"] = false,
            ["version"] = new JsonObject { ["major"] = instructions.Release, ["minor"] = 0, ["patch"] = 0 },

            // The engine would put its own stored variables into the arguments, secret ones included (the trial).
            ["skip_secret_interp"] = true,
            ["image_registry"] = new JsonArray(),
            ["extra_args"] = new JsonArray([.. settings.BuildArguments.Select(static a => JsonValue.Create(a))]),
        };

        var known = await client.CallAsync("read", "ListBuilds", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        _ = known.Any(b => b?["name"]?.GetValue<string>() == name)
            ? await client.CallAsync("write", "UpdateBuild", new JsonObject { ["id"] = name, ["config"] = config }, cancellationToken).ConfigureAwait(false)
            : await client.CallAsync("write", "CreateBuild", new JsonObject { ["name"] = name, ["config"] = config }, cancellationToken).ConfigureAwait(false);

        var id = await client.StartAsync("RunBuild", new JsonObject { ["build"] = name }, cancellationToken).ConfigureAwait(false);
        UpdateOutcome outcome;
        try
        {
            outcome = await client.WaitAsync(id, settings.BuildLimit, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            // The engine stops a running build within about a second (the trial); the cancel must not itself be cancelled.
            _ = await client.CallAsync("execute", "CancelBuild", new JsonObject { ["build"] = name }, CancellationToken.None).ConfigureAwait(false);
            if (exception is TimeoutException)
            {
                throw new EngineException(TimedOut);
            }

            throw;
        }

        if (!outcome.Success)
        {
            throw new EngineException(EngineException.DefaultCode, outcome.Text);
        }

        var matches = DigestPattern().Matches(outcome.Text);
        return matches.Count > 0
            ? matches[^1].Groups["d"].Value
            : throw new EngineException(EngineException.DefaultCode, "The build finished, but its log does not name the digest of the image.\n" + outcome.Text);
    }

    [GeneratedRegex(@"exporting manifest list (?<d>sha256:[0-9a-f]{64})", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DigestPattern();

    [GeneratedRegex(@"^(?<n>[0-9]+(\.[0-9]+)?)(?<u>[KMG]i?B|kB)\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LimitPattern();
}
