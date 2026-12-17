using System;
using Eolent.Kernel.Outbox;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>An application was started or stopped.</summary>
public sealed record ApplicationMoved(Guid ApplicationId, string Slug);

/// <summary>A release was built, or was not.</summary>
public sealed record ReleaseBuilt(Guid ApplicationId, string Slug, Guid ReleaseId, int Release, string State, string? FailureCode);

/// <summary>A deployment started or ended.</summary>
public sealed record DeploymentMoved(Guid ApplicationId, string Slug, Guid DeploymentId, Guid ReleaseId, int Release, string State, string? FailureCode);

/// <summary>The events of releases and deployments (PRD, section 7): ids, the short name, the number, the state and the failure code, never a log, a value or a person.</summary>
public static class DeploymentEvents
{
    /// <summary>The application runs again.</summary>
    public const string Started = "applications.application.started";

    /// <summary>The application was stopped.</summary>
    public const string Stopped = "applications.application.stopped";

    /// <summary>The removal of an application finished (A5).</summary>
    public const string Removed = "applications.application.removed";

    /// <summary>The images are there.</summary>
    public const string ReleaseBuilt = "applications.release.built";

    /// <summary>The build failed.</summary>
    public const string ReleaseFailed = "applications.release.failed";

    /// <summary>The first of its tasks was claimed.</summary>
    public const string DeploymentStarted = "applications.deployment.started";

    /// <summary>The release runs.</summary>
    public const string DeploymentSucceeded = "applications.deployment.succeeded";

    /// <summary>It failed, or its outcome is unknown; the state says which.</summary>
    public const string DeploymentFailed = "applications.deployment.failed";

    internal static void Publish(this IOutbox outbox, string name, HostedApplication application)
        => outbox.Publish(name, new ApplicationMoved(application.Id, application.Slug), application.Id.ToString());

    internal static void Publish(this IOutbox outbox, string name, HostedApplication application, Release release)
        => outbox.Publish(name, new ReleaseBuilt(application.Id, application.Slug, release.Id, release.Number, release.State, release.FailureCode), release.Id.ToString());

    internal static void Publish(this IOutbox outbox, string name, HostedApplication application, Release release, Deployment deployment)
        => outbox.Publish(name, new DeploymentMoved(application.Id, application.Slug, deployment.Id, release.Id, release.Number, deployment.State, deployment.FailureCode), deployment.Id.ToString());
}
