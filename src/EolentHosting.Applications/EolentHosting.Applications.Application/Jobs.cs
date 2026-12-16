using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;

namespace EolentHosting.Applications.Application;

/// <summary>Every minute: ends the tasks whose operator went silent (T5).</summary>
public sealed class EndLostTasksJob(IOperatorDispatcher dispatcher) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.Tasks.EndLost";

    /// <inheritdoc />
    public Task RunAsync(JobContext context, CancellationToken cancellationToken) => dispatcher.EndLostAsync(cancellationToken);
}

/// <summary>Daily: gives up old releases, unused uploads and old history (R4, U6).</summary>
public sealed class PruneReleasesJob(ICleanUp cleanUp) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.Releases.Prune";

    /// <inheritdoc />
    public Task RunAsync(JobContext context, CancellationToken cancellationToken) => cleanUp.RunAsync(cancellationToken);
}
