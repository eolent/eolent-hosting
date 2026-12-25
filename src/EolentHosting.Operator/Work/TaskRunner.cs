using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Proxy;
using EolentHosting.Operator.Rendering;
using EolentHosting.Operator.Source;

namespace EolentHosting.Operator.Work;

/// <summary>How a task ended, as the operator reports it.</summary>
/// <param name="Outcome"><c>Succeeded</c>, <c>Failed</c> or <c>Cancelled</c>.</param>
/// <param name="FailureCode">A stable code in three parts, for a failure.</param>
/// <param name="LogTail">The end of the log, without any secret value.</param>
/// <param name="Result">What the kind reports.</param>
public sealed record TaskOutcome(string Outcome, string? FailureCode = null, string? LogTail = null, JsonElement? Result = null);

/// <summary>The failure codes of the operator itself (PRD, T14).</summary>
public static class FailureCodes
{
    /// <summary>The source cannot be fetched: the Console gave none.</summary>
    public const string SourceUnavailable = "Operator.Source.Unavailable";

    /// <summary>The kind of the task is not one that this operator knows.</summary>
    public const string TaskUnsupported = "Operator.Task.Unsupported";

    /// <summary>Something went wrong that has no code of its own; the message is not sent, because it may quote a value.</summary>
    public const string TaskFailed = "Operator.Task.Failed";

    /// <summary>The operator has no proxy or no way to look at domains: its settings do not name them.</summary>
    public const string ProxyNotConfigured = "Operator.Proxy.NotConfigured";

    /// <summary>The table of a routing task holds something the proxy's file may not hold.</summary>
    public const string ProxyRefused = "Operator.Proxy.Refused";

    /// <summary>The operator does not know where the egress proxy reads its list.</summary>
    public const string EgressNotConfigured = "Operator.Egress.NotConfigured";

    /// <summary>The list of an egress task holds a name the filter may not hold.</summary>
    public const string EgressRefused = "Operator.Egress.Refused";
}

/// <summary>What the operator needs for the egress block: where the egress proxy reads its list.</summary>
/// <param name="Proxy">The egress proxy's list.</param>
public sealed record EgressSettings(IEgressProxy Proxy);

/// <summary>What the operator needs for the addresses (B9): the proxy, the look at a domain, and the settings of the file it writes.</summary>
/// <param name="Proxy">The proxy's admin API.</param>
/// <param name="Domains">The check of an own domain.</param>
/// <param name="Console">Where the Console is served, or null.</param>
/// <param name="SocketPath">The admin socket's path, which the file names again so that the proxy keeps it.</param>
/// <param name="AcmeEmail">The address for the certificate authority, or null.</param>
/// <param name="Wildcard">The wildcard certificate of the applications' addresses, or null for one certificate per address.</param>
public sealed record AddressSettings(IProxy Proxy, IDomainChecker Domains, ConsoleRoute? Console, string SocketPath, string? AcmeEmail, WildcardSettings? Wildcard = null);

/// <summary>
/// Does one task (PRD, T9, T13, T14): checks and unpacks the source, renders the deployment, asks the engine, and turns everything that goes wrong into a failure with a code and a log without secrets. It throws nothing
/// except when the process is stopped.
/// </summary>
public sealed class TaskRunner(ConsoleClient console, IEngine engine, ServerProfile profile, string workFolder, long unpackedBytes = SourceFolder.DefaultUnpackedBytes, AddressSettings? addresses = null, EgressSettings? egress = null, bool strictSources = true)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Does the task. A stop of the process or a cancel by the Console ends it as <c>Cancelled</c>.</summary>
    public async Task<TaskOutcome> RunAsync(ClaimedTask task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        // A build has no secret to scrub: BuildInstructions has no field for one, the engine gets none and skips its own stored variables (R1, the trial). Only a deployment carries secrets, and its scrubber replaces this one below.
        var scrubber = new Scrubber(null);
        try
        {
            var instructions = task.Instructions is JsonElement element ? element : JsonSerializer.SerializeToElement(task.Instructions, Options);
            switch (task.Kind)
            {
                case TaskKinds.Build:
                    return await BuildAsync(task, InstructionReader.Read<BuildInstructions>(instructions), cancellationToken).ConfigureAwait(false);
                case TaskKinds.Deploy:
                    var deploy = InstructionReader.Read<DeployInstructions>(instructions);
                    scrubber = new Scrubber(deploy.Secrets);
                    return await DeployAsync(deploy, scrubber, cancellationToken).ConfigureAwait(false);
                case TaskKinds.Start:
                    await engine.StartAsync(InstructionReader.Read<ApplicationInstructions>(instructions), cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                case TaskKinds.Stop:
                    await engine.StopAsync(InstructionReader.Read<ApplicationInstructions>(instructions), cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                case TaskKinds.Remove:
                    await engine.RemoveAsync(InstructionReader.Read<RemoveInstructions>(instructions), cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                case TaskKinds.Prune:
                    await engine.PruneAsync(InstructionReader.Read<PruneInstructions>(instructions), cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                case TaskKinds.Routing:
                    var routing = InstructionReader.Read<RoutingInstructions>(instructions);
                    if (addresses is null)
                    {
                        return new TaskOutcome("Failed", FailureCodes.ProxyNotConfigured, "The operator has no proxy set.");
                    }

                    if (addresses.Console is null)
                    {
                        return new TaskOutcome("Failed", FailureCodes.ProxyNotConfigured, "The operator does not know the Console's address, and a table without it would take the Console off the proxy.");
                    }

                    string file;
                    try
                    {
                        file = CaddyfileWriter.Write(routing.Routes, addresses.Console, addresses.SocketPath, addresses.AcmeEmail, addresses.Wildcard);
                    }
                    catch (ArgumentException refusal)
                    {
                        // The writer's messages name a kind of thing, never a value.
                        return new TaskOutcome("Failed", FailureCodes.ProxyRefused, refusal.Message);
                    }

                    await addresses.Proxy.ApplyAsync(file, cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                case TaskKinds.DomainCheck:
                    var check = InstructionReader.Read<DomainCheckInstructions>(instructions);
                    return addresses is null
                        ? new TaskOutcome("Failed", FailureCodes.ProxyNotConfigured, "The operator has no way to look at domains.")
                        : new TaskOutcome("Succeeded", Result: Serialize(await addresses.Domains.CheckAsync(check, cancellationToken).ConfigureAwait(false)));
                case TaskKinds.Egress:
                    var list = InstructionReader.Read<EgressInstructions>(instructions);
                    if (egress is null)
                    {
                        return new TaskOutcome("Failed", FailureCodes.EgressNotConfigured, "The operator does not know where the egress proxy reads its list.");
                    }

                    string filter;
                    try
                    {
                        filter = EgressFilterWriter.Write(list.Hosts);
                    }
                    catch (ArgumentException refusal)
                    {
                        // The writer's messages name a kind of thing, never a value.
                        return new TaskOutcome("Failed", FailureCodes.EgressRefused, refusal.Message);
                    }

                    await egress.Proxy.ApplyAsync(filter, cancellationToken).ConfigureAwait(false);
                    return new TaskOutcome("Succeeded");
                default:
                    return new TaskOutcome("Failed", FailureCodes.TaskUnsupported);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new TaskOutcome("Cancelled");
        }
        catch (RenderRefusedException refusal)
        {
            return new TaskOutcome("Failed", RenderRefusedException.Code, $"The instructions are refused at {scrubber.Clean(refusal.Field)}.");
        }
        catch (SourceRefusedException refusal)
        {
            return new TaskOutcome("Failed", SourceRefusedException.Code, scrubber.Clean(refusal.Message));
        }
        catch (EngineException failure)
        {
            return new TaskOutcome("Failed", IsCode(failure.Code) ? failure.Code : EngineException.DefaultCode, scrubber.Clean(failure.Log), Serialize(failure.Partial));
        }
        catch (ProxyException failure)
        {
            return new TaskOutcome("Failed", ProxyException.Code, scrubber.Clean(failure.Message));
        }
        catch (ConsoleUnavailableException)
        {
            // The source could not be fetched because the Console went away; the task is not repeated by itself (T6), so it says so.
            return new TaskOutcome("Failed", FailureCodes.SourceUnavailable);
        }
#pragma warning disable CA1031 // Whatever else goes wrong ends this task and nothing else; its message may quote a value, so only its type is said.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            // The operator's own log (for whoever runs the server) gets the type and the stack, never the message: a message may quote a value, and the scrubber may not know the deployment's secrets yet.
            Console.Error.WriteLine("The task failed with " + exception.GetType().FullName + "\n" + exception.StackTrace);
            return new TaskOutcome("Failed", FailureCodes.TaskFailed, $"The task failed with {exception.GetType().Name}.");
        }
    }

    private async Task<TaskOutcome> BuildAsync(ClaimedTask task, BuildInstructions build, CancellationToken cancellationToken)
    {
        // A folder of this task alone, gone when it ends, whatever happens.
        var folder = Path.Combine(Path.GetFullPath(workFolder), "builds", task.TaskId.ToString("N"));
        try
        {
            using (var download = await console.OpenSourceAsync(task.TaskId, task.ClaimToken, cancellationToken).ConfigureAwait(false))
            {
                if (download is null)
                {
                    return new TaskOutcome("Failed", FailureCodes.SourceUnavailable);
                }

                await SourceFolder.UnpackAsync(download.Content, build.Sha256, Path.Combine(folder, "src"), unpackedBytes, cancellationToken).ConfigureAwait(false);
            }

            // U7: the system's own files are written over the upload before anything is built.
            var differed = SystemFiles.Apply(Path.Combine(folder, "src"), strictSources);
            var result = await engine.BuildAsync(build, Path.Combine(folder, "src"), cancellationToken).ConfigureAwait(false);
            return new TaskOutcome("Succeeded", Result: Serialize(result with { DifferedFiles = differed }));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private async Task<TaskOutcome> DeployAsync(DeployInstructions deploy, Scrubber scrubber, CancellationToken cancellationToken)
    {
        // Everything is checked before the engine is asked for anything (F2, F3).
        var rendered = ComposeRenderer.Render(deploy, profile);
        try
        {
            var result = await engine.DeployAsync(deploy, rendered, cancellationToken).ConfigureAwait(false);
            return new TaskOutcome("Succeeded", Result: Serialize(result));
        }
        catch (EngineException failure)
        {
            return new TaskOutcome("Failed", IsCode(failure.Code) ? failure.Code : EngineException.DefaultCode, scrubber.Clean(failure.Log), Serialize(failure.Partial));
        }
    }

    private static JsonElement? Serialize(object? result) => result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), Options);

    // Three parts of letters, separated by dots: what the Console accepts as a failure code.
    private static bool IsCode(string code) => code.Split('.') is { Length: 3 } parts && Array.TrueForAll(parts, static p => p.Length > 0 && char.IsAsciiLetter(p[0]) && Array.TrueForAll([.. p], char.IsAsciiLetterOrDigit));
}
