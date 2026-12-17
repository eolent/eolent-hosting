using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The tasks, through the application's context and its tenant filter.</summary>
public sealed class EfOperatorTaskStore(EolentDbContext context) : IOperatorTaskStore
{
    /// <inheritdoc />
    public Task<OperatorTask?> FindAsync(Guid id, CancellationToken cancellationToken) => context.Set<OperatorTask>().FindAsync([id], cancellationToken).AsTask();

    /// <inheritdoc />
    public async Task<bool> HasChangedAsync(OperatorTask task, CancellationToken cancellationToken)
    {
        var read = context.Entry(task).Property(static e => e.Version).OriginalValue;
        return await context.Set<OperatorTask>().AsNoTracking().Where(e => e.Id == task.Id).Select(static e => e.Version).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) != read;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperatorTask>> OpenForAsync(IReadOnlyCollection<Guid> subjectIds, CancellationToken cancellationToken)
    {
        var subjects = subjectIds.ToList();
        return await context.Set<OperatorTask>().Where(e => subjects.Contains(e.SubjectId) && e.FinishedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperatorTask>> QueuedAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<OperatorTask>().Where(e => e.ApplicationId == applicationId && e.State == TaskStates.Queued).OrderBy(static e => e.CreatedAt).ThenBy(static e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<string?> LastStateAsync(Guid applicationId, string kind, CancellationToken cancellationToken)
        => context.Set<OperatorTask>().Where(e => e.ApplicationId == applicationId && e.Kind == kind)
            .OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Select(static e => e.State).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperatorTask>> WaitingForAsync(Guid taskId, CancellationToken cancellationToken)
        => await context.Set<OperatorTask>().Where(e => e.RequiresTaskId == taskId && e.State == TaskStates.Queued).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> SilentSinceAsync(DateTimeOffset before, CancellationToken cancellationToken)
        => await context.Set<OperatorTask>().Where(e => e.State == TaskStates.Running && e.HeartbeatAt < before).Select(static e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<ListPage<OperatorTask>> ListAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken)
        => context.Set<OperatorTask>().Where(e => e.ApplicationId == applicationId).PageAsync(static e => new ListPosition(e.CreatedAt, e.Id), limit, after, cancellationToken);

    /// <inheritdoc />
    public void Add(OperatorTask task) => context.Add(task);
}

/// <summary>The releases and deployments, through the application's context and its tenant filter.</summary>
public sealed class EfDeploymentStore(EolentDbContext context) : IDeploymentStore
{
    private static readonly string[] Kept = [ReleaseStates.Waiting, ReleaseStates.Building, ReleaseStates.Built];

    /// <inheritdoc />
    public Task<Release?> ReleaseAsync(Guid applicationId, Guid id, CancellationToken cancellationToken)
        => context.Set<Release>().SingleOrDefaultAsync(e => e.ApplicationId == applicationId && e.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<Release> RequiredReleaseAsync(Guid id, CancellationToken cancellationToken) => context.Set<Release>().SingleAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<Deployment?> DeploymentAsync(Guid applicationId, Guid id, CancellationToken cancellationToken)
        => context.Set<Deployment>().SingleOrDefaultAsync(e => e.ApplicationId == applicationId && e.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<Deployment> RequiredDeploymentAsync(Guid id, CancellationToken cancellationToken) => context.Set<Deployment>().SingleAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Deployment>> OpenAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<Deployment>().Where(e => e.ApplicationId == applicationId && e.FinishedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<int> LastNumberAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<Release>().Where(e => e.ApplicationId == applicationId).MaxAsync(static e => (int?)e.Number, cancellationToken).ConfigureAwait(false) ?? 0;

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, bool>> HasWebAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken)
    {
        var wanted = releaseIds.Distinct().ToList();
        return await context.Set<Release>().AsNoTracking().Where(e => wanted.Contains(e.Id))
            .Join(context.Set<SourceUpload>(), static r => r.UploadId, static u => u.Id, static (r, u) => new { r.Id, u.HasWeb })
            .ToDictionaryAsync(static e => e.Id, static e => e.HasWeb, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, int>> NumbersAsync(IReadOnlyCollection<Guid> releaseIds, CancellationToken cancellationToken)
    {
        var wanted = releaseIds.Distinct().ToList();
        return await context.Set<Release>().Where(e => wanted.Contains(e.Id)).ToDictionaryAsync(static e => e.Id, static e => e.Number, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Release>> KeptReleasesAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<Release>().Where(e => e.ApplicationId == applicationId && Kept.Contains(e.State)).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<Guid?> PreviousReleaseAsync(Guid applicationId, Guid currentReleaseId, CancellationToken cancellationToken)
        => context.Set<Deployment>().Where(e => e.ApplicationId == applicationId && e.State == DeploymentStates.Succeeded && e.ReleaseId != currentReleaseId)
            .OrderByDescending(static e => e.FinishedAt).Select(static e => (Guid?)e.ReleaseId).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SourceUpload>> UnusedUploadsAsync(Guid applicationId, DateTimeOffset before, CancellationToken cancellationToken)
        => await context.Set<SourceUpload>()
            .Where(e => e.ApplicationId == applicationId && e.DeletedAt == null && e.CreatedAt < before
                && !context.Set<Release>().Any(r => r.UploadId == e.Id && (Kept.Contains(r.State) || r.UpdatedAt >= before)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<ListPage<Release>> ReleasesAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken)
        => context.Set<Release>().Where(e => e.ApplicationId == applicationId).PageAsync(static e => new ListPosition(e.CreatedAt, e.Id), limit, after, cancellationToken);

    /// <inheritdoc />
    public Task<ListPage<Deployment>> DeploymentsAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken)
        => context.Set<Deployment>().Where(e => e.ApplicationId == applicationId).PageAsync(static e => new ListPosition(e.CreatedAt, e.Id), limit, after, cancellationToken);

    /// <inheritdoc />
    public void Add(Release release) => context.Add(release);

    /// <inheritdoc />
    public void Add(Deployment deployment) => context.Add(deployment);
}

/// <summary>Keyset paging, newest first: stable under inserts, no offset to skip. The id breaks ties between items of the same instant.</summary>
internal static class Paging
{
    /// <summary>One page, not tracked.</summary>
    /// <param name="items">What is listed.</param>
    /// <param name="position">A constructor call with the two columns, for example <c>e => new ListPosition(e.CreatedAt, e.Id)</c>.</param>
    /// <param name="limit">The size of the page.</param>
    /// <param name="after">The end of the page before.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    public static async Task<ListPage<T>> PageAsync<T>(this IQueryable<T> items, Expression<Func<T, ListPosition>> position, int limit, ListPosition? after, CancellationToken cancellationToken)
        where T : class
    {
        var columns = (NewExpression)position.Body;
        var created = Expression.Lambda<Func<T, DateTimeOffset>>(columns.Arguments[0], position.Parameters);
        var id = Expression.Lambda<Func<T, Guid>>(columns.Arguments[1], position.Parameters);
        if (after is not null)
        {
            var (at, last) = (Expression.Constant(after.CreatedAt), Expression.Constant(after.Id));
            var earlier = Expression.LessThan(created.Body, at);
            var tied = Expression.AndAlso(Expression.Equal(created.Body, at), Expression.LessThan(Expression.Call(id.Body, nameof(Guid.CompareTo), null, last), Expression.Constant(0)));
            items = items.Where(Expression.Lambda<Func<T, bool>>(Expression.OrElse(earlier, tied), position.Parameters));
        }

        var rows = await items.AsNoTracking().OrderByDescending(created).ThenByDescending(id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ListPage<T>([.. rows.Take(limit)], rows.Count > limit);
    }
}
