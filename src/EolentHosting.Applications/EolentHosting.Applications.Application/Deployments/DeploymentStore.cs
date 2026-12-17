using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>The releases and deployments of the current tenant, tracked unless it says otherwise.</summary>
public interface IDeploymentStore
{
    /// <summary>Whether the upload of each of these releases has a web project.</summary>
    Task<IReadOnlyDictionary<Guid, bool>> HasWebAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken);

    /// <summary>One release of an application, or null.</summary>
    Task<Release?> ReleaseAsync(Guid applicationId, Guid id, CancellationToken cancellationToken);

    /// <summary>The release of a task.</summary>
    Task<Release> RequiredReleaseAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>One deployment of an application, or null.</summary>
    Task<Deployment?> DeploymentAsync(Guid applicationId, Guid id, CancellationToken cancellationToken);

    /// <summary>The deployment of a task.</summary>
    Task<Deployment> RequiredDeploymentAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The deployments of an application that have not ended: at most one waits and one runs (D2).</summary>
    Task<IReadOnlyList<Deployment>> OpenAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The highest number a release of the application has; 0 when there is none.</summary>
    Task<int> LastNumberAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The numbers of these releases, by id.</summary>
    Task<IReadOnlyDictionary<Guid, int>> NumbersAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken);

    /// <summary>The releases of an application that wait, are being built or are built (R4).</summary>
    Task<IReadOnlyList<Release>> KeptReleasesAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The release that ran before <paramref name="currentReleaseId"/>: that of the latest successful deployment of another release; null when there is none.</summary>
    Task<Guid?> PreviousReleaseAsync(Guid applicationId, Guid currentReleaseId, CancellationToken cancellationToken);

    /// <summary>The uploads of an application that still have their file, none of whose releases is one of <see cref="KeptReleasesAsync"/> in the database, and that nobody used after <paramref name="before"/> (U6).</summary>
    Task<IReadOnlyList<SourceUpload>> UnusedUploadsAsync(Guid applicationId, DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>A page of the releases of an application, newest first, not tracked.</summary>
    Task<ListPage<Release>> ReleasesAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken);

    /// <summary>A page of the deployments of an application, newest first, not tracked.</summary>
    Task<ListPage<Deployment>> DeploymentsAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new release.</summary>
    void Add(Release release);

    /// <summary>Starts tracking a new deployment.</summary>
    void Add(Deployment deployment);
}
