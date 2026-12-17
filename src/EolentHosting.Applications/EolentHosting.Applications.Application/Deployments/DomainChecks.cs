using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Persistence;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>Asks the operator to look at the pending own domains (N3), one task per application that has one.</summary>
public sealed class DomainChecks(IApplicationPartsStore parts, RoutingRequests routing, IUnitOfWork unit, TimeProvider time)
{
    /// <summary>Requests the checks and saves them.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var applications = await parts.WithPendingDomainsAsync(time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        foreach (var applicationId in applications)
        {
            await routing.RequestCheckAsync(applicationId, cancellationToken).ConfigureAwait(false);
        }

        if (applications.Count > 0)
        {
            await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Every 5 minutes: asks for the check of the pending own domains (N3).</summary>
public sealed class CheckDomainsJob(DomainChecks checks) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.Domains.Check";

    /// <inheritdoc />
    public Task RunAsync(JobContext context, CancellationToken cancellationToken) => checks.RunAsync(cancellationToken);
}
