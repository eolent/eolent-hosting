using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Databases;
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

    /// <summary>How long a new release has to answer that it is ready (D5).</summary>
    public TimeSpan ConfirmLimit { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How often the host is asked while confirming.</summary>
    public TimeSpan ConfirmInterval { get; init; } = TimeSpan.FromSeconds(2);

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
public sealed partial class KomodoEngine(KomodoClient client, ServerProfile profile, KomodoSettings settings, IDatabases? databases = null, IReadiness? readiness = null, TimeProvider? time = null) : IEngine, IDisposable
{
    /// <summary>The failure code of a migration step that failed.</summary>
    public const string MigrationFailed = "Operator.Deploy.MigrationFailed";

    /// <summary>The failure code of a release that did not answer that it is ready in time.</summary>
    public const string NotReady = "Operator.Deploy.NotReady";

    /// <summary>The failure code of a start that the engine could not do.</summary>
    public const string StartFailed = "Operator.Deploy.StartFailed";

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
    public async Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(rendered);
        if (databases is null || readiness is null)
        {
            throw new EngineException(NoEngine.Code, "The engine has no database or no way to ask the host whether it is ready.");
        }

        var clock = time ?? TimeProvider.System;
        var application = instructions.Application;
        var stack = settings.StackPrefix + application;

        // Nothing is sent to the engine before the whole environment is written: a value it cannot hold stops here (the values are not in the message).
        var environment = EnvironmentFile.Write(rendered.Environment);
        var password = instructions.Secrets.TryGetValue(Names.DatabasePassword, out var secret) ? secret : instructions.Settings.GetValueOrDefault(Names.DatabasePassword);
        if (password is null)
        {
            throw new EngineException(EngineException.DefaultCode, "The deployment has no password for the database.");
        }

        await databases.EnsureAsync(application, password, cancellationToken).ConfigureAwait(false);
        var before = await databases.MigrationsAsync(application, cancellationToken).ConfigureAwait(false);

        // What runs now, so that it can be put back (D5).
        var previous = instructions.PreviousRelease is null ? null : await ReadStackAsync(stack, cancellationToken).ConfigureAwait(false);
        await WriteStackAsync(stack, rendered.ComposeFile, environment, cancellationToken).ConfigureAwait(false);

        // The migration is a step of its own, and the old version keeps answering while it runs (the trial).
        var migration = await client.RunAsync("RunStackService", new JsonObject { ["stack"] = stack, ["service"] = "migrate", ["no_tty"] = true, ["no_deps"] = true }, settings.ChangeLimit, cancellationToken).ConfigureAwait(false);
        var afterMigration = await databases.MigrationsAsync(application, cancellationToken).ConfigureAwait(false);
        var applied = afterMigration != before;
        if (!migration.Success)
        {
            await PutBackAsync(stack, previous, cancellationToken).ConfigureAwait(false);
            throw new EngineException(MigrationFailed, migration.Text) { Partial = new DeployResult(applied, afterMigration.Latest, false, null) };
        }

        var started = clock.GetUtcNow();
        var start = await client.RunAsync("DeployStack", new JsonObject { ["stack"] = stack }, settings.ChangeLimit, cancellationToken).ConfigureAwait(false);
        if (!start.Success)
        {
            var restored = await RestoreAsync(stack, previous, applied, cancellationToken).ConfigureAwait(false);
            throw new EngineException(StartFailed, start.Text) { Partial = new DeployResult(applied, afterMigration.Latest, restored, null) };
        }

        // The engine's success is not the application's: only the host's own answer counts (D5).
        var until = clock.GetUtcNow() + settings.ConfirmLimit;
        while (!await readiness.IsReadyAsync(application, cancellationToken).ConfigureAwait(false))
        {
            if (clock.GetUtcNow() >= until)
            {
                var restored = await RestoreAsync(stack, previous, applied, cancellationToken).ConfigureAwait(false);
                throw new EngineException(NotReady, "The host did not answer that it is ready in time.") { Partial = new DeployResult(applied, afterMigration.Latest, restored, null) };
            }

            await Task.Delay(settings.ConfirmInterval, clock, cancellationToken).ConfigureAwait(false);
        }

        return new DeployResult(applied, afterMigration.Latest, false, (int)Math.Min((clock.GetUtcNow() - started).TotalMilliseconds, int.MaxValue));
    }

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
    public async Task RemoveAsync(RemoveInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        if (!Names.IsApplication(instructions.Application))
        {
            throw new EngineException(EngineException.DefaultCode, "The application's name is not a short name.");
        }

        if (databases is null)
        {
            throw new EngineException(NoEngine.Code, "The engine has no administrator connection to the database, so it cannot remove the database of an application.");
        }

        var stack = settings.StackPrefix + instructions.Application;
        var known = await client.CallAsync("read", "ListStacks", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        if (known.Any(k => k?["name"]?.GetValue<string>() == stack))
        {
            // The containers and the network first.
            await ChangeAsync("DestroyStack", instructions.Application, cancellationToken).ConfigureAwait(false);
        }

        // Then the volumes that the project made, also when a first attempt already deleted the stack and failed later.
        var volumes = await client.CallAsync("read", "ListDockerVolumes", new JsonObject { ["server"] = settings.Server }, cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        foreach (var name in volumes.Select(static v => v?["name"]?.GetValue<string>()).OfType<string>().Where(n => n.StartsWith(stack + "_", StringComparison.Ordinal) || n == Names.KeysVolume(instructions.Application)))
        {
            var deleted = await client.RunAsync("DeleteVolume", new JsonObject { ["server"] = settings.Server, ["name"] = name }, settings.ChangeLimit, cancellationToken).ConfigureAwait(false);
            if (!deleted.Success)
            {
                throw new EngineException(EngineException.DefaultCode, deleted.Text);
            }
        }

        // The stack itself last, so that the name can be used again.
        if (known.Any(k => k?["name"]?.GetValue<string>() == stack))
        {
            _ = await client.CallAsync("write", "DeleteStack", new JsonObject { ["id"] = stack }, cancellationToken).ConfigureAwait(false);
        }

        // Every release goes: nothing is kept.
        await PruneAsync(new PruneInstructions(instructions.Application, []), cancellationToken).ConfigureAwait(false);
        await databases.DropAsync(instructions.Application, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        var repository = $"{profile.ImageRepositoryPrefix}/{instructions.Application}-";
        var keep = instructions.KeepReleases.ToHashSet();
        var images = await client.CallAsync("read", "ListDockerImages", new JsonObject { ["server"] = settings.Server }, cancellationToken).ConfigureAwait(false) as JsonArray ?? [];

        // The engine lists one entry for an image that has several tags (a release built again from the same source is the same image) and names them all in "tags" (the first real server). Every tag that is ours is judged on its own; the entry's name is the fallback for an engine that lists no tags.
        var doomed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in images.OfType<JsonObject>())
        {
            var tags = entry["tags"] is JsonArray listed ? listed.Select(static t => t?.GetValue<string>()).OfType<string>().ToList() : [];
            if (tags.Count == 0 && entry["name"]?.GetValue<string>() is { } only)
            {
                tags.Add(only);
            }

            foreach (var name in tags)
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

                if (tag == "latest" || (ReleaseOf(tag) is { } release && !keep.Contains(release)))
                {
                    _ = doomed.Add(name);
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

    // The release before it, as the engine has it: the file and the environment.
    private async Task<(string File, string Environment)?> ReadStackAsync(string stack, CancellationToken cancellationToken)
    {
        var known = await client.CallAsync("read", "ListStacks", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        if (!known.Any(k => k?["name"]?.GetValue<string>() == stack))
        {
            return null;
        }

        var config = (await client.CallAsync("read", "GetStack", new JsonObject { ["stack"] = stack }, cancellationToken).ConfigureAwait(false))?["config"];
        return config?["file_contents"]?.GetValue<string>() is { } file ? (file, config["environment"]?.GetValue<string>() ?? string.Empty) : null;
    }

    private async Task WriteStackAsync(string stack, string file, string environment, CancellationToken cancellationToken)
    {
        var config = new JsonObject
        {
            ["server_id"] = settings.Server,
            ["project_name"] = stack,
            ["file_contents"] = file,
            ["environment"] = environment,

            // The engine would put its own stored variables into the file and the environment, secret ones included (the trial).
            ["skip_secret_interp"] = true,
            ["auto_pull"] = false,
            ["run_build"] = false,
        };
        var known = await client.CallAsync("read", "ListStacks", [], cancellationToken).ConfigureAwait(false) as JsonArray ?? [];
        _ = known.Any(k => k?["name"]?.GetValue<string>() == stack)
            ? await client.CallAsync("write", "UpdateStack", new JsonObject { ["id"] = stack, ["config"] = config }, cancellationToken).ConfigureAwait(false)
            : await client.CallAsync("write", "CreateStack", new JsonObject { ["name"] = stack, ["config"] = config }, cancellationToken).ConfigureAwait(false);
    }

    // The stack goes back to the file of the release before; what runs was not touched.
    private async Task PutBackAsync(string stack, (string File, string Environment)? previous, CancellationToken cancellationToken)
    {
        if (previous is { } before)
        {
            await WriteStackAsync(stack, before.File, before.Environment, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // D5: when no migration was applied the release before is started again; when one was, the system does not guess.
    private async Task<bool> RestoreAsync(string stack, (string File, string Environment)? previous, bool migrationApplied, CancellationToken cancellationToken)
    {
        if (migrationApplied || previous is not { } before)
        {
            return false;
        }

        await WriteStackAsync(stack, before.File, before.Environment, CancellationToken.None).ConfigureAwait(false);
        var outcome = await client.RunAsync("DeployStack", new JsonObject { ["stack"] = stack }, settings.ChangeLimit, CancellationToken.None).ConfigureAwait(false);
        return outcome.Success;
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

        // An image for one platform is named "exporting manifest sha256:" (the first real build on a server); one with attestations or several platforms also has "exporting manifest list sha256:", which comes last.
        var matches = DigestPattern().Matches(outcome.Text);
        return matches.Count > 0
            ? matches[^1].Groups["d"].Value
            : throw new EngineException(EngineException.DefaultCode, "The build finished, but its log does not name the digest of the image.\n" + outcome.Text);
    }

    [GeneratedRegex(@"exporting manifest (?:list )?(?<d>sha256:[0-9a-f]{64})", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DigestPattern();

    [GeneratedRegex(@"^(?<n>[0-9]+(\.[0-9]+)?)(?<u>[KMG]i?B|kB)\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LimitPattern();
}
