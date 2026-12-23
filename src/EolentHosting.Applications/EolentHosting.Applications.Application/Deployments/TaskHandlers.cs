using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Outbox;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>Reading what the operator reports.</summary>
internal static class Reports
{
    private static readonly SearchValues<char> HexadecimalDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>The result of the kind, or <paramref name="empty"/> when there is none; a result of another form is refused.</summary>
    public static T Read<T>(OperatorTaskEnd ended, T empty)
        where T : class
    {
        try
        {
            return ended.Result is { ValueKind: not JsonValueKind.Null } result ? result.Deserialize<T>(JsonSerializerOptions.Web) ?? empty : empty;
        }
        catch (JsonException)
        {
            throw new EolentValidationException([ValidationItem.Invalid("/result")]);
        }
    }

    public static async Task<HostedApplication> RequiredAsync(this IHostedApplicationStore applications, Guid id, CancellationToken cancellationToken)
        => await applications.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    // As EF Core names them: a time and a C# identifier.
    public static bool IsMigration(string? text) => text is { Length: > 15 and <= 200 } && text[14] == '_' && text.AsSpan(0, 14).IndexOfAnyExceptInRange('0', '9') < 0 && text.All(static c => char.IsLetterOrDigit(c) || c == '_');

    public static bool IsDigest(string? text) => text is { Length: 71 } && text.StartsWith("sha256:", StringComparison.Ordinal) && text.AsSpan(7).IndexOfAnyExcept(HexadecimalDigits) < 0;
}

/// <summary>The build of a release (R1, R2).</summary>
public sealed class BuildHandler(IHostedApplicationStore applications, IDeploymentStore deployments, ISourceUploadStore uploads, IUploadFiles files, IApplicationPartsStore parts, IOutbox outbox, TimeProvider time) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Build;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        HostedApplicationService.ThrowIfRemoved(application);
        var release = await deployments.RequiredReleaseAsync(task.SubjectId, cancellationToken).ConfigureAwait(false);
        var upload = await uploads.GetAsync(application.Id, release.UploadId, cancellationToken).ConfigureAwait(false);
        if (upload is null || upload.DeletedAt is not null || !files.Exists(upload.Id))
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.SourceGone);
        }

        var now = time.GetUtcNow();
        var web = upload.HasWeb ? WebValues.Of(await parts.SettingsAsync(application.Id, cancellationToken).ConfigureAwait(false)) : null;
        release.StartBuild(web is null ? null : WebValues.Digest(web), now);

        // A release is built for the deployment that asked for it, which is under way from here.
        var deployment = (await deployments.OpenAsync(application.Id, cancellationToken).ConfigureAwait(false)).Single(d => d.ReleaseId == release.Id);
        deployment.Start(application.CurrentReleaseId, now);
        deployment.Reach(DeploymentSteps.Build, now);
        outbox.Publish(DeploymentEvents.DeploymentStarted, application, release, deployment);
        return new BuildInstructions(application.Slug, release.Number, upload.Id, upload.Sha256, web);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ended);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        var release = await deployments.RequiredReleaseAsync(task.SubjectId, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        switch (ended.Outcome)
        {
            case TaskOutcomes.Succeeded:
                var result = Reports.Read(ended, new BuildResult(null));
                if (!Reports.IsDigest(result.HostImageDigest) || (release.WebSettingsDigest is null ? result.WebImageDigest is not null : !Reports.IsDigest(result.WebImageDigest)))
                {
                    throw new EolentValidationException([ValidationItem.Invalid("/result")]);
                }

                release.FinishBuild(result.HostImageDigest!, result.WebImageDigest, ended.LogTail, result.DifferedFiles, now);
                outbox.Publish(DeploymentEvents.ReleaseBuilt, application, release);
                break;
            case TaskOutcomes.Cancelled:
                release.Cancel(ended.LogTail, now);
                break;
            default:
                // A lost build counts as failed (R2): nothing that runs was touched.
                release.Fail(ended.FailureCode!, ended.LogTail, now);
                outbox.Publish(DeploymentEvents.ReleaseFailed, application, release);
                break;
        }
    }
}

/// <summary>The deployment itself, after the build (D3 to D6, D9).</summary>
public sealed class DeployHandler(IHostedApplicationStore applications, IDeploymentStore deployments, IOperatorTaskStore tasks, IApplicationPartsStore parts, SecretText secrets, IOutbox outbox, TimeProvider time, RoutingRequests routing, EgressRequests egress) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Deploy;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        HostedApplicationService.ThrowIfRemoved(application);
        var deployment = await deployments.RequiredDeploymentAsync(task.SubjectId, cancellationToken).ConfigureAwait(false);
        var release = await deployments.RequiredReleaseAsync(deployment.ReleaseId, cancellationToken).ConfigureAwait(false);

        // Checked again: all of this can have changed since the request.
        if (release.State != ReleaseStates.Built)
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.ReleaseNotBuilt, ("release", release.Number), ("state", release.State));
        }

        var settings = await parts.SettingsAsync(application.Id, cancellationToken).ConfigureAwait(false);
        DeploymentErrors.ThrowIfMissing(application, settings);
        if (release.WebSettingsDigest is { } built && built != WebValues.Digest(WebValues.Of(settings)))
        {
            throw ApplicationErrors.Conflict(DeploymentErrors.WebSettingsChanged);
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in await secrets.ValuesAsync(application.Id, cancellationToken).ConfigureAwait(false))
        {
            values[name] = value ?? throw ApplicationErrors.Conflict(DeploymentErrors.SecretUnreadable, ("name", name));
        }

        application.MarkValuesRead(time.GetUtcNow());
        if (deployment.State == DeploymentStates.Waiting)
        {
            deployment.Start(application.CurrentReleaseId, time.GetUtcNow());
            outbox.Publish(DeploymentEvents.DeploymentStarted, application, release, deployment);
        }

        int? previous = application.CurrentReleaseId is { } current ? (await deployments.NumbersAsync([current], cancellationToken).ConfigureAwait(false))[current] : null;
        return new DeployInstructions(
            application.Slug,
            release.Number,
            previous,
            release.HostImageDigest!,
            release.WebImageDigest,
            application.TenancyMode,
            application.SignInMode,
            application.MemoryMegabytes,
            settings.ToDictionary(static s => s.Name, static s => s.Value, StringComparer.Ordinal),
            values,
            application.Egress);
    }

    /// <inheritdoc />
    public async Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        (await deployments.RequiredDeploymentAsync(task.SubjectId, cancellationToken).ConfigureAwait(false)).Reach(reached, time.GetUtcNow());
    }

    /// <inheritdoc />
    public async Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ended);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        var deployment = await deployments.RequiredDeploymentAsync(task.SubjectId, cancellationToken).ConfigureAwait(false);
        var release = await deployments.RequiredReleaseAsync(deployment.ReleaseId, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        switch (ended)
        {
            case { Outcome: TaskOutcomes.Succeeded }:
                await SucceedAsync(application, deployment, release, task, ended, now, cancellationToken).ConfigureAwait(false);
                return;
            case { Outcome: TaskOutcomes.Lost }:
                deployment.Abandon(DeploymentStates.Lost, now);
                break;
            case { Outcome: TaskOutcomes.Failed }:
                var result = Reports.Read(ended, new DeployResult());
                deployment.Fail(ended.FailureCode!, result.MigrationsApplied, result.RestoredPrevious, Interruption(result), ended.LogTail, now);
                break;
            case { Required: { Outcome: TaskOutcomes.Failed or TaskOutcomes.Lost } required }:
                // The build did not work, and that is how the deployment failed; its log is with the release.
                deployment.Fail(required.FailureCode!, migrationsApplied: false, restoredPrevious: false, null, null, now);
                break;
            default:
                deployment.Abandon(DeploymentStates.Cancelled, now);
                return;
        }

        outbox.Publish(DeploymentEvents.DeploymentFailed, application, release, deployment);
    }

    private async Task SucceedAsync(HostedApplication application, Deployment deployment, Release release, OperatorTaskInfo task, OperatorTaskEnd ended, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = Reports.Read(ended, new DeployResult());
        if (result.MigrationsApplied is not { } migrated || result.RestoredPrevious || !Reports.IsMigration(result.LatestMigration))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/result")]);
        }

        deployment.Succeed(migrated, Interruption(result), ended.LogTail, now);
        release.MarkDeployed(result.LatestMigration, now);
        application.MarkDeployed(release.Id, task.ClaimedAt!.Value, now);

        // Somebody asked to stop it in the meantime: that is done next, and it is what they want.
        if (!(await tasks.QueuedAsync(application.Id, cancellationToken).ConfigureAwait(false)).Any(static t => t.Kind == TaskKinds.Stop))
        {
            application.Want(WantedStates.Running, now);
        }

        outbox.Publish(DeploymentEvents.DeploymentSucceeded, application, release, deployment);

        // It runs now (and the first deployment makes its address): the proxy is told.
        await routing.RequestAsync(application.Id, cancellationToken).ConfigureAwait(false);

        // A closed application's sign-in host is on the list from now on (G3).
        if (application.Egress == EgressModes.Closed)
        {
            await egress.RequestAsync(application.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    private static int? Interruption(DeployResult result)
        => result.InterruptionMilliseconds is < 0 ? throw new EolentValidationException([ValidationItem.Invalid("/result")]) : result.InterruptionMilliseconds;
}

/// <summary>Starting and stopping (A4). How it ended is in the list of the application's tasks; what runs is in the operator's next report (A3).</summary>
public abstract class MoveHandler(IHostedApplicationStore applications, IDeploymentStore deployments, IOutbox outbox, string kind, string done, RoutingRequests routing) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => kind;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        HostedApplicationService.ThrowIfRemoved(application);
        var release = application.CurrentReleaseId ?? throw ApplicationErrors.Conflict(DeploymentErrors.NothingDeployed);
        return new ApplicationInstructions(application.Slug, (await deployments.NumbersAsync([release], cancellationToken).ConfigureAwait(false))[release]);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ended);
        if (ended.Outcome == TaskOutcomes.Succeeded)
        {
            outbox.Publish(done, await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false));
            await routing.RequestAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Starting.</summary>
public sealed class StartHandler(IHostedApplicationStore applications, IDeploymentStore deployments, IOutbox outbox, RoutingRequests routing) : MoveHandler(applications, deployments, outbox, TaskKinds.Start, DeploymentEvents.Started, routing);

/// <summary>Stopping.</summary>
public sealed class StopHandler(IHostedApplicationStore applications, IDeploymentStore deployments, IOutbox outbox, RoutingRequests routing) : MoveHandler(applications, deployments, outbox, TaskKinds.Stop, DeploymentEvents.Stopped, routing);

/// <summary>Taking an application off the server (A5). The short name is free again when it has succeeded.</summary>
public sealed class RemovalHandler(IHostedApplicationStore applications, IOutbox outbox, TimeProvider time, RoutingRequests routing, ISignInClients signIn) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Remove;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        return new RemoveInstructions(application.Slug);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ended);
        if (ended.Outcome == TaskOutcomes.Succeeded)
        {
            var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
            application.MarkRemoved(time.GetUtcNow());
            await DeleteSignInClientAsync(application, cancellationToken).ConfigureAwait(false);
            outbox.Publish(DeploymentEvents.Removed, application);
            await routing.RequestAsync(application.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    // The project of a hosted application is deleted at the identity provider; the record says when that was confirmed. A provider that does not answer leaves it to the upkeep job, which tries again (plan HOSTING-APP-SIGN-IN-PLAN, C5).
    private async Task DeleteSignInClientAsync(HostedApplication application, CancellationToken cancellationToken)
    {
        if (application.SignInProjectId is null || application.SignInClientDeletedAt is not null)
        {
            return;
        }

        try
        {
            if (await signIn.DeleteAsync(application.SignInProjectId, cancellationToken).ConfigureAwait(false))
            {
                application.MarkSignInClientDeleted(time.GetUtcNow());
            }
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
        {
            // Not confirmed: the upkeep job tries again.
        }
    }
}

/// <summary>Deleting the images no kept release needs (R4). The list is made when the task is claimed, so it is right whatever happened before.</summary>
public sealed class PruneHandler(IHostedApplicationStore applications, IDeploymentStore deployments) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Prune;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var application = await applications.RequiredAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        var kept = await deployments.KeptReleasesAsync(application.Id, cancellationToken).ConfigureAwait(false);
        return new PruneInstructions(application.Slug, [.. kept.Where(static r => r.State == ReleaseStates.Built).Select(static r => r.Number).Order()]);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken) => Task.CompletedTask;
}
