using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Engine;

/// <summary>What runs on the server, as the engine sees it (PRD, T10).</summary>
/// <param name="Applications">Per application the observed state and the sizes.</param>
/// <param name="LimitsMegabytes">The sum of the memory limits of what was started.</param>
public sealed record EngineObservation(IReadOnlyList<ReportedApplication> Applications, int LimitsMegabytes);

/// <summary>The engine could not do what it was asked. The message and the log reach the Console only after every secret value is replaced by its name.</summary>
public sealed class EngineException : Exception
{
    /// <summary>The code when the engine does not name one.</summary>
    public const string DefaultCode = "Operator.Engine.Failed";

    /// <summary>Creates the exception.</summary>
    public EngineException()
        : this(DefaultCode)
    {
    }

    /// <summary>Creates the exception with a code.</summary>
    /// <param name="code">A stable code in three parts.</param>
    public EngineException(string code)
        : this(code, null)
    {
    }

    /// <summary>Creates the exception with a code and the end of the log.</summary>
    /// <param name="code">A stable code in three parts.</param>
    /// <param name="log">The end of the log, or null.</param>
    public EngineException(string code, string? log)
        : base(code)
    {
        Code = code;
        Log = log;
    }

    /// <summary>The failure code.</summary>
    public string Code { get; } = DefaultCode;

    /// <summary>The end of the log.</summary>
    public string? Log { get; }

    /// <summary>What is known of a deployment that failed.</summary>
    public DeployResult? Partial { get; init; }
}

/// <summary>
/// What the operator asks of the engine (Komodo, in the next step B7). The operator checks, renders and unpacks first; the engine gets only what passed. Every method may be carried out again (T6).
/// </summary>
public interface IEngine
{
    /// <summary>Builds the images of a release from the unpacked source.</summary>
    Task<BuildResult> BuildAsync(BuildInstructions instructions, string sourceFolder, CancellationToken cancellationToken);

    /// <summary>Migrates, starts and confirms a release with the file and the environment that the renderer made.</summary>
    Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken);

    /// <summary>Starts what was stopped.</summary>
    Task StartAsync(ApplicationInstructions instructions, CancellationToken cancellationToken);

    /// <summary>Stops and keeps everything.</summary>
    Task StopAsync(ApplicationInstructions instructions, CancellationToken cancellationToken);

    /// <summary>Deletes the images that no kept release needs.</summary>
    Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken);

    /// <summary>Takes the application off the server for good (A5): the stack with its volumes, every image, the database and its login. Nothing is left, and what is gone already is no failure.</summary>
    Task RemoveAsync(RemoveInstructions instructions, CancellationToken cancellationToken);

    /// <summary>What runs now.</summary>
    Task<EngineObservation> ObserveAsync(CancellationToken cancellationToken);
}

/// <summary>The engine of a process that has none yet: it observes nothing and every change fails with a code that says so.</summary>
public sealed class NoEngine : IEngine
{
    /// <summary>The failure code of every change.</summary>
    public const string Code = "Operator.Engine.NotConfigured";

    /// <inheritdoc />
    public Task<BuildResult> BuildAsync(BuildInstructions instructions, string sourceFolder, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc />
    public Task<DeployResult> DeployAsync(DeployInstructions instructions, RenderedDeployment rendered, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc />
    public Task StartAsync(ApplicationInstructions instructions, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc />
    public Task StopAsync(ApplicationInstructions instructions, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc />
    public Task PruneAsync(PruneInstructions instructions, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc/>
    public Task RemoveAsync(RemoveInstructions instructions, CancellationToken cancellationToken) => throw new EngineException(Code);

    /// <inheritdoc />
    public Task<EngineObservation> ObserveAsync(CancellationToken cancellationToken) => Task.FromResult(new EngineObservation([], 0));
}
