using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>What a client sends to deploy: exactly one of the two.</summary>
/// <param name="UploadId">An upload, which is built into a new release first.</param>
/// <param name="ReleaseId">A release that is built.</param>
/// <param name="ConfirmMigrations">D7: for a rollback to a release that does not know the latest migration: the person confirms that the newer migrations only added things.</param>
public sealed record CreateDeployment(Guid? UploadId = null, Guid? ReleaseId = null, bool ConfirmMigrations = false);

/// <summary>What people ask for: deploy, cancel, start, stop (A4, D1, D2, D8). Each stores its record and its tasks in one transaction (T1).</summary>
public sealed class DeploymentService(
    IDeploymentStore deployments,
    ISourceUploadStore uploads,
    IApplicationPartsStore parts,
    IOperatorTaskStore tasks,
    OperatorTaskService queue,
    IUnitOfWork unit,
    ICallerAccessor callers,
    IIdGenerator ids,
    TimeProvider time)
{
    /// <summary>Asks for a deployment. One that still waits is replaced (D2).</summary>
    public async Task<(Deployment Deployment, Release Release)> CreateAsync(HostedApplication application, CreateDeployment request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(request);
        HostedApplicationService.ThrowIfRemoved(application);
        if (request.UploadId is null == request.ReleaseId is null)
        {
            throw new EolentValidationException([request.UploadId is null ? ValidationItem.Required("/uploadId") : ValidationItem.Invalid("/releaseId")]);
        }

        var settings = await parts.SettingsAsync(application.Id, cancellationToken).ConfigureAwait(false);
        DeploymentErrors.ThrowIfMissing(application, settings);

        var now = time.GetUtcNow();
        var (release, reason, confirmed) = request.ReleaseId is { } releaseId
            ? await ExistingAsync(application, releaseId, request.ConfirmMigrations, settings, now, cancellationToken).ConfigureAwait(false)
            : (await NewReleaseAsync(application, request.UploadId!.Value, now, cancellationToken).ConfigureAwait(false), DeploymentReasons.Deploy, false);
        await SupersedeAsync(application.Id, now, cancellationToken).ConfigureAwait(false);

        var deployment = new Deployment
        {
            Id = ids.NewId(),
            ApplicationId = application.Id,
            ReleaseId = release.Id,
            Reason = reason,
            MigrationsConfirmedAdditive = confirmed,
            RequestedBySubject = callers.Current?.Id.ToString(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        deployments.Add(deployment);
        Guid? build = release.State == ReleaseStates.Waiting ? await queue.RequestAsync(application.Id, TaskKinds.Build, release.Id, null, cancellationToken).ConfigureAwait(false) : null;
        await queue.RequestAsync(application.Id, TaskKinds.Deploy, deployment.Id, build, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return (deployment, release);
    }

    /// <summary>Cancels a deployment before it changes anything that runs (D8). While its build runs the operator is asked to stop, so the deployment ends a little later.</summary>
    /// <returns>Whether it has ended.</returns>
    public async Task<bool> CancelAsync(Deployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var open = await tasks.OpenForAsync([deployment.Id, deployment.ReleaseId], cancellationToken).ConfigureAwait(false);
        var run = open.SingleOrDefault(static t => t.Kind == TaskKinds.Deploy);
        if (run is not { State: TaskStates.Queued })
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.NotCancellable);
        }

        switch (open.SingleOrDefault(t => t.Id == run.RequiresTaskId))
        {
            case { State: TaskStates.Running } build:
                build.RequestCancel(time.GetUtcNow());
                break;
            case { } build:
                await queue.CancelAsync(build, cancellationToken).ConfigureAwait(false);
                break;
            default:
                await queue.CancelAsync(run, cancellationToken).ConfigureAwait(false);
                break;
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return deployment.HasEnded;
    }

    /// <summary>Starts or stops what was deployed (A4). The same request again, while the first one waits, adds nothing.</summary>
    public async Task MoveAsync(HostedApplication application, bool run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        HostedApplicationService.ThrowIfRemoved(application);
        if (application.CurrentReleaseId is null)
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.NothingDeployed);
        }

        application.Want(run ? WantedStates.Running : WantedStates.Stopped, time.GetUtcNow());
        var kind = run ? TaskKinds.Start : TaskKinds.Stop;
        var queued = await tasks.QueuedAsync(application.Id, cancellationToken).ConfigureAwait(false);
        if (queued.Count == 0 || queued[^1].Kind != kind)
        {
            await queue.RequestAsync(application.Id, kind, application.Id, null, cancellationToken).ConfigureAwait(false);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes an application off the server (A5). The person types the short name again. The application is removed for every other change from now on; its short name is free again when the task has finished. The same request again adds nothing.</summary>
    public async Task RemoveAsync(HostedApplication application, string? typedName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (!string.Equals(typedName, application.Slug, StringComparison.Ordinal))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/name")]);
        }

        // Finished means RemovedAt: a removal that failed is asked for again by the same request, once no removal is open.
        if (application.RemovedAt is not null)
        {
            return;
        }

        if ((await tasks.OpenForAsync([application.Id], cancellationToken).ConfigureAwait(false)).Any(static t => t.Kind == TaskKinds.Remove))
        {
            return;
        }

        application.Want(WantedStates.Removed, time.GetUtcNow());
        await queue.RequestAsync(application.Id, TaskKinds.Remove, application.Id, null, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(Release Release, string Reason, bool MigrationsConfirmedAdditive)> ExistingAsync(HostedApplication application, Guid releaseId, bool confirmMigrations, IReadOnlyList<ApplicationSetting> settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var release = await deployments.ReleaseAsync(application.Id, releaseId, cancellationToken).ConfigureAwait(false) ?? throw new EolentValidationException([ValidationItem.Invalid("/releaseId")]);
        if (release.State != ReleaseStates.Built)
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.ReleaseNotBuilt, ("release", release.Number), ("state", release.State));
        }

        var reason = DeploymentReasons.Deploy;
        var confirmed = false;
        if (application.CurrentReleaseId is { } current)
        {
            var running = (await deployments.NumbersAsync([current], cancellationToken).ConfigureAwait(false))[current];
            reason = release.Number == running ? DeploymentReasons.ChangedSettings : release.Number < running ? DeploymentReasons.Rollback : DeploymentReasons.Deploy;

            // D7: an earlier release is deployed at once when it knows the latest migration of the database; else the person confirms that the newer ones only added things.
            if (reason == DeploymentReasons.Rollback)
            {
                var latest = (await deployments.ReleaseAsync(application.Id, current, cancellationToken).ConfigureAwait(false))?.LatestMigration;
                if (latest != release.LatestMigration)
                {
                    if (!confirmMigrations)
                    {
                        throw ApplicationErrors.Conflict(DeploymentErrors.MigrationsNewer, ("release", release.Number), ("known", release.LatestMigration ?? "none"), ("latest", latest ?? "none"));
                    }

                    confirmed = true;
                }
            }
        }

        // The web project has other values built in than the ones that are set now: the same source is built again (C6).
        return release.WebSettingsDigest is { } built && built != WebValues.Digest(WebValues.Of(settings))
            ? (await NewReleaseAsync(application, release.UploadId, now, cancellationToken).ConfigureAwait(false), reason, confirmed)
            : (release, reason, confirmed);
    }

    private async Task<Release> NewReleaseAsync(HostedApplication application, Guid uploadId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var upload = await uploads.GetAsync(application.Id, uploadId, cancellationToken).ConfigureAwait(false) ?? throw new EolentValidationException([ValidationItem.Invalid("/uploadId")]);
        if (upload.DeletedAt is not null)
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.SourceGone);
        }

        var release = new Release { Id = ids.NewId(), ApplicationId = application.Id, UploadId = upload.Id, Number = await deployments.LastNumberAsync(application.Id, cancellationToken).ConfigureAwait(false) + 1, CreatedAt = now, UpdatedAt = now };
        deployments.Add(release);
        return release;
    }

    // Both its tasks are still queued: it waits. Their records are ended here and not by the handlers, because the state is another one.
    private async Task SupersedeAsync(Guid applicationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var waiting = (await deployments.OpenAsync(applicationId, cancellationToken).ConfigureAwait(false)).SingleOrDefault(static d => d.State == DeploymentStates.Waiting);
        if (waiting is null)
        {
            return;
        }

        foreach (var task in await tasks.OpenForAsync([waiting.Id, waiting.ReleaseId], cancellationToken).ConfigureAwait(false))
        {
            task.End(TaskStates.Cancelled, OperatorTaskErrors.Superseded, now);
        }

        waiting.Abandon(DeploymentStates.Superseded, now);
        var release = await deployments.RequiredReleaseAsync(waiting.ReleaseId, cancellationToken).ConfigureAwait(false);
        if (release.State == ReleaseStates.Waiting)
        {
            release.Cancel(null, now);
        }
    }

    // Two requests at once, or a request and a claim: one is saved, the other is told to try again.
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.Busy);
        }
    }
}
