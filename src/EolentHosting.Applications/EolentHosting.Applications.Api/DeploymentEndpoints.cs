using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EolentHosting.Applications.Api;

/// <summary>A release. <c>buildLogTail</c> is the end of the build log, only when one release is read: in a list it is always null.</summary>
public sealed record ReleaseResponse(
    Guid Id,
    int Number,
    Guid UploadId,
    string State,
    string? LatestMigration,
    IReadOnlyList<string> DifferedFiles,
    string? FailureCode,
    string? BuildLogTail,
    DateTimeOffset? BuildStartedAt,
    DateTimeOffset? BuildFinishedAt,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The releases of an application, newest first.</summary>
public sealed record ReleaseListResponse(IReadOnlyList<ReleaseResponse> Items, string? NextCursor);

/// <summary>What removing an application asks for (A5).</summary>
/// <param name="Name">The application's short name, typed again.</param>
public sealed record RemoveApplication(string? Name);

/// <summary>A step of a deployment with its times.</summary>
public sealed record DeploymentStepResponse(string Step, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>
/// A deployment, complete for a program that follows it (D10): it has ended when <c>finishedAt</c> is set. <c>logTail</c> is the end of its log, that of the build when the build failed; only when one deployment is
/// read, in a list it is always null. <c>migrationsApplied</c> is null while that is not known. <c>address</c> is the one under the root domain.
/// </summary>
public sealed record DeploymentResponse(
    Guid Id,
    Guid ReleaseId,
    int Release,
    Guid? PreviousReleaseId,
    string Reason,
    bool MigrationsConfirmedAdditive,
    string State,
    string? Step,
    IReadOnlyList<DeploymentStepResponse> Steps,
    bool? MigrationsApplied,
    bool RestoredPrevious,
    int? InterruptionMilliseconds,
    string? FailureCode,
    string? LogTail,
    string? Address,
    string? RequestedBySubject,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The deployments of an application, newest first.</summary>
public sealed record DeploymentListResponse(IReadOnlyList<DeploymentResponse> Items, string? NextCursor);

/// <summary>A piece of work of the operator for an application. <c>Lost</c>: the operator went silent, and how it ended is not known (T6).</summary>
public sealed record OperatorTaskResponse(
    Guid Id,
    string Kind,
    Guid SubjectId,
    string State,
    bool CancelRequested,
    string? FailureCode,
    DateTimeOffset? ClaimedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The work for an application, newest first.</summary>
public sealed record OperatorTaskListResponse(IReadOnlyList<OperatorTaskResponse> Items, string? NextCursor);

/// <summary>Deploying, following, cancelling; starting and stopping.</summary>
public static class DeploymentEndpoints
{
    private const string Module = ApplicationsEndpoints.Module;
    private const string Root = "/api/v1/applications/{applicationId}";
    private const string Read = "Applications.Applications.Read";
    private const string Operate = "Applications.Applications.Operate";
    private const string RemovePermission = "Applications.Applications.Remove";
    private const string Deploy = "Applications.Deployments.Create";

    private static readonly ListQuerySpec Spec = Lists.NewestFirst();

    /// <summary>Maps the operations.</summary>
    public static IEndpointRouteBuilder MapDeploymentOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        MapDeployments(endpoints);
        MapReleases(endpoints);
        endpoints
            .MapPost(Root + "/actions/remove", async (string applicationId, HttpContext context, HostedApplicationService applications, DeploymentService service, InstallationSettings settings) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var request = await context.ReadBodyAsync<RemoveApplication>().ConfigureAwait(false);
                await service.RemoveAsync(application, request?.Name, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(HostedApplicationEndpoints.Show(application, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)), statusCode: StatusCodes.Status202Accepted);
            })
            .RequirePermission(RemovePermission)
            .EolentOperation(Module, "applicationsApplicationsRemove", Tenancy.TenantScoped, nameof(HostedApplication), "Remove an application for good: its containers, database, login, volumes and images. The body holds the short name again. The application changes no more from now on; its short name is free again when the removal has finished (the list of its tasks shows it). The record and its history stay.")
            .Idempotent()
            .Accepts<RemoveApplication>("application/json")
            .Produces<HostedApplicationResponse>(StatusCodes.Status202Accepted);
        Move("start", "applicationsApplicationsStart", run: true, "Start an application that was stopped, with the release that was deployed last. Nothing is built or migrated. The list of its tasks shows how it ended.");
        Move("stop", "applicationsApplicationsStop", run: false, "Stop an application. Everything is kept. The list of its tasks shows how it ended.");
        return endpoints;

        void Move(string action, string operationId, bool run, string summary) => endpoints
            .MapPost(Root + "/actions/" + action, async (string applicationId, HttpContext context, HostedApplicationService applications, DeploymentService service, InstallationSettings settings) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                await service.MoveAsync(application, run, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(HostedApplicationEndpoints.Show(application, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)), statusCode: StatusCodes.Status202Accepted);
            })
            .RequirePermission(Operate)
            .EolentOperation(Module, operationId, Tenancy.TenantScoped, nameof(HostedApplication), summary)
            .Produces<HostedApplicationResponse>(StatusCodes.Status202Accepted);
    }

    private static void MapDeployments(IEndpointRouteBuilder endpoints)
    {
        const string entity = nameof(Deployment);
        endpoints.MapPost(Root + "/deployments", async (string applicationId, HttpContext context, HostedApplicationService applications, DeploymentService service, InstallationSettings settings) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var (deployment, release) = await service.CreateAsync(application, await context.ReadBodyAsync<CreateDeployment>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                return Results.Created($"/api/v1/applications/{application.Id}/deployments/{deployment.Id}", Show(deployment, release.Number, null, await AddressAsync(application, context, settings).ConfigureAwait(false)));
            })
            .RequirePermission(Deploy)
            .EolentOperation(Module, "applicationsDeploymentsCreate", Tenancy.TenantScoped, entity, "Deploy an upload, which is built into a new release first, or a release that is built. It waits for what is under way for this application and replaces a deployment that still waits. Read it again until finishedAt is set.")
            .Idempotent()
            .Accepts<CreateDeployment>("application/json")
            .Produces<DeploymentResponse>(StatusCodes.Status201Created);
        endpoints.MapGet(Root + "/deployments", async (string applicationId, HttpContext context, HostedApplicationService applications, IDeploymentStore store, InstallationSettings settings, ListCursorCodec codec) =>
            {
                var request = Parse(context);
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var purpose = "applications-deployments:" + application.Id;
                var page = await store.DeploymentsAsync(application.Id, request.Limit, Lists.After(codec, purpose, request), context.RequestAborted).ConfigureAwait(false);
                var numbers = await store.NumbersAsync([.. page.Items.Select(static d => d.ReleaseId)], context.RequestAborted).ConfigureAwait(false);
                var address = await AddressAsync(application, context, settings).ConfigureAwait(false);
                var next = page.HasMore ? Lists.Next(codec, purpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
                return Results.Json(new DeploymentListResponse([.. page.Items.Select(d => Show(d, numbers[d.ReleaseId], null, address))], next));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsDeploymentsList", Tenancy.TenantScoped, entity, "The deployments of an application, newest first, without their logs.")
            .EolentList(Spec)
            .Produces<DeploymentListResponse>(StatusCodes.Status200OK);
        endpoints.MapGet(Root + "/deployments/{deploymentId}", async (string applicationId, string deploymentId, HttpContext context, HostedApplicationService applications, IDeploymentStore store, InstallationSettings settings) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var deployment = await store.DeploymentAsync(application.Id, Requests.ParseId(deploymentId), context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
                return Results.Json(await ShowWholeAsync(application, deployment, context, store, settings).ConfigureAwait(false));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsDeploymentsGet", Tenancy.TenantScoped, entity, "One deployment with its step, its outcome and the end of its log. Ask at most once a second while it runs.")
            .Produces<DeploymentResponse>(StatusCodes.Status200OK);
        endpoints.MapPost(Root + "/deployments/{deploymentId}/actions/cancel", async (string applicationId, string deploymentId, HttpContext context, HostedApplicationService applications, IDeploymentStore store, DeploymentService service, InstallationSettings settings) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var deployment = await store.DeploymentAsync(application.Id, Requests.ParseId(deploymentId), context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
                var ended = await service.CancelAsync(deployment, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(await ShowWholeAsync(application, deployment, context, store, settings).ConfigureAwait(false), statusCode: ended ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);
            })
            .RequirePermission(Deploy)
            .EolentOperation(Module, "applicationsDeploymentsCancel", Tenancy.TenantScoped, entity, "Cancel a deployment before it changes anything that runs. While it is being built the answer is 202 and it ends a little later. Once the operator has begun to deploy it is refused.")
            .Produces<DeploymentResponse>(StatusCodes.Status200OK)
            .Produces<DeploymentResponse>(StatusCodes.Status202Accepted);
    }

    private static void MapReleases(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Root + "/releases", async (string applicationId, HttpContext context, HostedApplicationService applications, IDeploymentStore store, ListCursorCodec codec) =>
            {
                var request = Parse(context);
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var purpose = "applications-releases:" + application.Id;
                var page = await store.ReleasesAsync(application.Id, request.Limit, Lists.After(codec, purpose, request), context.RequestAborted).ConfigureAwait(false);
                var next = page.HasMore ? Lists.Next(codec, purpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
                return Results.Json(new ReleaseListResponse([.. page.Items.Select(static r => Show(r, null))], next));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsReleasesList", Tenancy.TenantScoped, nameof(Release), "The releases of an application, newest first, without their build logs.")
            .EolentList(Spec)
            .Produces<ReleaseListResponse>(StatusCodes.Status200OK);
        endpoints.MapGet(Root + "/releases/{releaseId}", async (string applicationId, string releaseId, HttpContext context, HostedApplicationService applications, IDeploymentStore store) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var release = await store.ReleaseAsync(application.Id, Requests.ParseId(releaseId), context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
                return Results.Json(Show(release, release.BuildLogTail));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsReleasesGet", Tenancy.TenantScoped, nameof(Release), "One release with the end of its build log.")
            .Produces<ReleaseResponse>(StatusCodes.Status200OK);
        endpoints.MapGet(Root + "/tasks", async (string applicationId, HttpContext context, HostedApplicationService applications, IOperatorTaskStore store, ListCursorCodec codec) =>
            {
                var request = Parse(context);
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var purpose = "applications-tasks:" + application.Id;
                var page = await store.ListAsync(application.Id, request.Limit, Lists.After(codec, purpose, request), context.RequestAborted).ConfigureAwait(false);
                var next = page.HasMore ? Lists.Next(codec, purpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
                return Results.Json(new OperatorTaskListResponse([.. page.Items.Select(static t => new OperatorTaskResponse(t.Id, t.Kind, t.SubjectId, t.State, t.CancelRequested, t.FailureCode, t.ClaimedAt, t.FinishedAt, t.CreatedAt, t.UpdatedAt))], next));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsTasksList", Tenancy.TenantScoped, nameof(OperatorTask), "What was and is to be done on the server for an application, newest first, for 30 days. Here is how a start or a stop ended.")
            .EolentList(Spec)
            .Produces<OperatorTaskListResponse>(StatusCodes.Status200OK);
    }

    private static ListRequest Parse(HttpContext context)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        Lists.CheckSort(request);
        return request.IncludeTotal ? throw new EolentValidationException([ValidationItem.InvalidParameter("includeTotal")]) : request;
    }

    private static Task<HostedApplication> Application(string applicationId, HttpContext context, HostedApplicationService applications)
        => applications.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted);

    private static async Task<string?> AddressAsync(HostedApplication application, HttpContext context, InstallationSettings settings)
        => HostedApplicationEndpoints.Address(application, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false));

    private static async Task<DeploymentResponse> ShowWholeAsync(HostedApplication application, Deployment deployment, HttpContext context, IDeploymentStore store, InstallationSettings settings)
    {
        var release = await store.RequiredReleaseAsync(deployment.ReleaseId, context.RequestAborted).ConfigureAwait(false);
        var log = deployment.LogTail ?? (deployment.State == DeploymentStates.Failed && release.State == ReleaseStates.Failed ? release.BuildLogTail : null);
        return Show(deployment, release.Number, log, await AddressAsync(application, context, settings).ConfigureAwait(false));
    }

    private static ReleaseResponse Show(Release r, string? log) => new(r.Id, r.Number, r.UploadId, r.State, r.LatestMigration, r.DifferedFiles, r.FailureCode, log, r.BuildStartedAt, r.BuildFinishedAt, r.Version, r.CreatedAt, r.UpdatedAt);

    private static DeploymentResponse Show(Deployment d, int release, string? log, string? address) => new(
        d.Id,
        d.ReleaseId,
        release,
        d.PreviousReleaseId,
        d.Reason,
        d.MigrationsConfirmedAdditive,
        d.State,
        d.Step,
        [.. d.StepTimes.Select(static s => new DeploymentStepResponse(s.Step, s.StartedAt, s.FinishedAt))],
        d.MigrationsApplied,
        d.RestoredPrevious,
        d.InterruptionMilliseconds,
        d.FailureCode,
        log,
        address,
        d.RequestedBySubject,
        d.StartedAt,
        d.FinishedAt,
        d.Version,
        d.CreatedAt,
        d.UpdatedAt);
}
