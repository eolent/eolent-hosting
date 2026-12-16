using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Persistence;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>Gives up what is no longer needed (R4, U6), one application per unit of work.</summary>
public sealed class RetentionService(IHostedApplicationStore applications, IDeploymentStore deployments, IOperatorTaskStore tasks, OperatorTaskService queue, InstallationSettings settings, IUnitOfWork unit, TimeProvider time)
{
    /// <summary>How long an upload that led to nothing is kept (U6).</summary>
    public static readonly TimeSpan UnusedUploadKept = TimeSpan.FromDays(1);

    /// <summary>How long finished tasks and the logs of deployments are kept (ERD).</summary>
    public static readonly TimeSpan HistoryKept = TimeSpan.FromDays(30);

    /// <summary>Prunes the releases of an application that are over the limit, and marks its unused uploads as deleted.</summary>
    /// <returns>The uploads whose files are to be deleted now that this is saved.</returns>
    public async Task<IReadOnlyList<Guid>> CleanAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        if (await applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false) is not { } application)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var used = (await deployments.OpenAsync(applicationId, cancellationToken).ConfigureAwait(false)).Select(static d => d.ReleaseId).ToHashSet();
        if (application.CurrentReleaseId is { } current)
        {
            used.Add(current);
            if (await deployments.PreviousReleaseAsync(applicationId, current, cancellationToken).ConfigureAwait(false) is { } previous)
            {
                used.Add(previous);
            }
        }

        var built = (await deployments.KeptReleasesAsync(applicationId, cancellationToken).ConfigureAwait(false)).Where(static r => r.State == ReleaseStates.Built).OrderByDescending(static r => r.Number).ToList();
        var old = built.Skip(await settings.KeptReleasesAsync(cancellationToken).ConfigureAwait(false)).Where(r => !used.Contains(r.Id)).ToList();
        foreach (var release in old)
        {
            // First the record, so that nobody deploys it any more; then the images.
            release.Prune(now);
        }

        // A clean-up that did not succeed left images of releases that are marked already, so nothing else would ask for it again.
        if (old.Count > 0 || await tasks.LastStateAsync(applicationId, TaskKinds.Prune, cancellationToken).ConfigureAwait(false) is TaskStates.Failed or TaskStates.Cancelled or TaskStates.Lost)
        {
            await queue.RequestAsync(applicationId, TaskKinds.Prune, applicationId, null, cancellationToken).ConfigureAwait(false);
        }

        // The source of a release that was pruned just now goes in the next run: the query sees what is saved.
        var unused = await deployments.UnusedUploadsAsync(applicationId, now - UnusedUploadKept, cancellationToken).ConfigureAwait(false);
        foreach (var upload in unused)
        {
            upload.DeletedAt = now;
        }

        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return [.. unused.Select(static u => u.Id)];
    }
}

/// <summary>The clean-up of everything, as the daily job runs it.</summary>
public interface ICleanUp
{
    /// <summary>Cleans the applications of the current tenant, deletes their old history, and deletes files that belong to no upload.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}
