using System;
using System.Linq;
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

/// <summary>What the table of addresses was when a routing task was asked for last, in this process. It starts empty, so the first run after a start asks, and a changed root domain or address is asked for within five minutes.</summary>
public sealed class RoutingMemory
{
    private string? _last;

    /// <summary>Whether this is not the table that was asked for last; remembers it when it is not.</summary>
    /// <param name="fingerprint">The table as text.</param>
    public bool Changed(string fingerprint)
    {
        var previous = Interlocked.Exchange(ref _last, fingerprint);
        return previous != fingerprint;
    }

    /// <summary>Forgets the table, so that the next run asks again (the task could not be requested).</summary>
    public void Forget() => Interlocked.Exchange(ref _last, null);
}

/// <summary>Asks for a routing task when the table of addresses is not the one asked for last. The table is the whole installation's, so a start of the Console, a root domain that was set and an address that changed without a deployment all reach the proxy without waiting for a deployment.</summary>
public sealed class RoutingReconciler(IHostedApplicationStore applications, InstallationSettings settings, RoutingRequests routing, RoutingMemory memory, IUnitOfWork unit)
{
    /// <summary>Compares and, when it differs, requests and saves.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // The task belongs to an application of this tenant; a tenant without a running application has nobody to ask through, and another tenant's run asks.
        var own = await applications.RunningAsync(cancellationToken).ConfigureAwait(false);
        if (own.Count == 0)
        {
            return;
        }

        var table = RoutingHandler.Table(await applications.RoutedAsync(cancellationToken).ConfigureAwait(false), await settings.RootDomainAsync(cancellationToken).ConfigureAwait(false));
        if (!memory.Changed(string.Join('\n', table.Select(static r => r.Host + ">" + r.Application + ">" + r.Upstream + ">" + r.RedirectTo))))
        {
            return;
        }

        try
        {
            await routing.RequestAsync(own[0].Id, cancellationToken).ConfigureAwait(false);
            await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            memory.Forget();
            throw;
        }
    }
}

/// <summary>Every 5 minutes: asks for the table of addresses when it changed or the Console began (N1).</summary>
public sealed class ReconcileRoutingJob(RoutingReconciler reconciler) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.Routing.Reconcile";

    /// <inheritdoc />
    public Task RunAsync(JobContext context, CancellationToken cancellationToken) => reconciler.RunAsync(cancellationToken);
}
