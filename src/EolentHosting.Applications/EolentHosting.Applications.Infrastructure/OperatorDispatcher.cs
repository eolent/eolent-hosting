using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Events;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Tenants;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>A task that may be claimed.</summary>
internal sealed record ClaimableTask(Guid Id, Guid TenantId, Guid ApplicationId);

/// <summary>An application that is not removed, and whose it is.</summary>
internal sealed record ApplicationOwner(string Slug, Guid TenantId);

/// <summary>A row of the cross-tenant routing question.</summary>
internal sealed record RoutedRow(Guid Id, string Slug, bool Web);

/// <summary>A row of the cross-tenant sign-in question.</summary>
internal sealed record SignInRow(Guid Id, string ProjectId, bool Removed, bool ClientDeleted);

/// <summary>A row of the cross-tenant domain question.</summary>
internal sealed record RoutedDomainRow(Guid ApplicationId, string HostName, bool IsPrimary);

/// <summary>
/// The four questions of this module that have no tenant: what can be claimed on a server, whose a task is, which uploads exist, and whose the applications of a report are. They are raw SQL because the data layer rightly filters everything else.
/// They answer ids only; whatever is done with them runs in the tenant of the row.
/// </summary>
internal static class AcrossTenants
{
    /// <summary>The queued tasks of a server that may run now (T2, T3), oldest first.</summary>
    public static Task<List<ClaimableTask>> ClaimableAsync(this EolentDbContext context, string server, CancellationToken cancellationToken)
        => context.Database.SqlQuery<ClaimableTask>($"""
            select t."Id", t."TenantId", t."ApplicationId" from applications_tasks t
            where t."Server" = {server} and t."State" = 'Queued'
              and not exists (select 1 from applications_tasks r where r."TenantId" = t."TenantId" and r."ApplicationId" = t."ApplicationId" and r."State" = 'Running')
              and (t."RequiresTaskId" is null or exists (select 1 from applications_tasks q where q."Id" = t."RequiresTaskId" and q."State" = 'Succeeded'))
            order by t."CreatedAt", t."Id"
            limit 100
            """).ToListAsync(cancellationToken);

    /// <summary>The tenant of a task, or null when there is none with this id.</summary>
    public static async Task<Guid?> TenantOfAsync(this EolentDbContext context, Guid taskId, CancellationToken cancellationToken)
        => await context.Database.SqlQuery<Guid?>($"""select "TenantId" as "Value" from applications_tasks where "Id" = {taskId}""").SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The applications that are not removed and have one of these short names, with their tenants (T12).</summary>
    public static Task<List<ApplicationOwner>> OwnersAsync(this EolentDbContext context, IReadOnlyList<string> slugs, CancellationToken cancellationToken)
        => context.Database.SqlQuery<ApplicationOwner>($"""select a."Slug", a."TenantId" from applications_applications a where a."RemovedAt" is null and a."Slug" = any({slugs.ToArray()})""").ToListAsync(cancellationToken);

    /// <summary>The applications that run and have a release, of all tenants, with whether the release has a web project (N1).</summary>
    public static Task<List<RoutedRow>> RoutedApplicationsAsync(this EolentDbContext context, CancellationToken cancellationToken)
        => context.Database.SqlQuery<RoutedRow>($"""
            select a."Id", a."Slug", coalesce(u."HasWeb", false) as "Web"
            from applications_applications a
            left join applications_releases r on r."Id" = a."CurrentReleaseId"
            left join applications_uploads u on u."Id" = r."UploadId"
            where a."RemovedAt" is null and a."WantedState" = 'Running' and a."CurrentReleaseId" is not null
            order by a."Slug"
            """).ToListAsync(cancellationToken);

    /// <summary>The sign-in clients of the applications of all tenants, as the records say (the reconciler of the sign-in clients).</summary>
    public static Task<List<SignInRow>> SignInRecordsAsync(this EolentDbContext context, CancellationToken cancellationToken)
        => context.Database.SqlQuery<SignInRow>($"""
            select a."Id", a."SignInProjectId" as "ProjectId", a."RemovedAt" is not null as "Removed", a."SignInClientDeletedAt" is not null as "ClientDeleted"
            from applications_applications a where a."SignInProjectId" is not null
            """).ToListAsync(cancellationToken);

    /// <summary>The active own domains of the applications of all tenants (N1).</summary>
    public static Task<List<RoutedDomainRow>> ActiveDomainsAsync(this EolentDbContext context, IReadOnlyList<Guid> applicationIds, CancellationToken cancellationToken)
        => context.Database.SqlQuery<RoutedDomainRow>($"""select d."ApplicationId", d."HostName", coalesce(d."IsPrimary", false) as "IsPrimary" from applications_domains d where d."State" = 'Active' and d."ApplicationId" = any({applicationIds.ToArray()})""").ToListAsync(cancellationToken);

    /// <summary>Those of the uploads that still own their file.</summary>
    public static Task<List<Guid>> WithFileAsync(this EolentDbContext context, IReadOnlyList<Guid> uploadIds, CancellationToken cancellationToken)
        => context.Database.SqlQuery<Guid>($"""select "Id" as "Value" from applications_uploads where "DeletedAt" is null and "Id" = any({uploadIds.ToArray()})""").ToListAsync(cancellationToken);
}

/// <summary>When this process began to watch the tasks. While the Console did not run nobody could reach it, so that time is not silence (T5).</summary>
public sealed class WatchStart(TimeProvider time)
{
    /// <summary>The time.</summary>
    public DateTimeOffset At { get; } = time.GetUtcNow();
}

/// <inheritdoc cref="IOperatorDispatcher" />
public sealed partial class OperatorDispatcher(IServiceScopeFactory scopes, WatchStart start, TimeProvider time, ITenancyMode tenancy, ILogger<OperatorDispatcher> logger) : IOperatorDispatcher
{
    /// <inheritdoc />
    public async Task<ClaimedTask?> ClaimAsync(string server, CancellationToken cancellationToken)
    {
        List<ClaimableTask> candidates;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            candidates = await scope.ServiceProvider.GetRequiredService<EolentDbContext>().ClaimableAsync(server, cancellationToken).ConfigureAwait(false);
        }

        // An application whose oldest task could not be claimed is left alone until the next call: a newer task must not overtake it (T2).
        var passed = new HashSet<Guid>();
        foreach (var candidate in candidates.Where(c => !passed.Contains(c.ApplicationId)))
        {
            using var tenant = InTenant(candidate.TenantId);
            if (await TryClaimAsync(candidate.Id, cancellationToken).ConfigureAwait(false) is { } claimed)
            {
                return claimed;
            }

            passed.Add(candidate.ApplicationId);
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<TaskHeartbeatAnswer> HeartbeatAsync(Guid taskId, TaskHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        using var tenant = InTenant(await TenantOfAsync(taskId, cancellationToken).ConfigureAwait(false));
        return await RetryAsync((service, token) => service.HeartbeatAsync(taskId, heartbeat, token), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReportAsync(Guid taskId, TaskReport report, CancellationToken cancellationToken)
    {
        using var tenant = InTenant(await TenantOfAsync(taskId, cancellationToken).ConfigureAwait(false));
        await RetryAsync(
            async (service, token) =>
            {
                await service.ReportAsync(taskId, report, token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ServerReportAnswer> ReportAsync(ServerReportRequest report, CancellationToken cancellationToken)
    {
        OperatorReportService.Validate(report, time.GetUtcNow());
        var slugs = (report.Applications ?? []).Select(static a => a.Application!).ToList();
        List<ApplicationOwner> owners;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            owners = slugs.Count == 0 ? [] : await scope.ServiceProvider.GetRequiredService<EolentDbContext>().OwnersAsync(slugs, cancellationToken).ConfigureAwait(false);
        }

        // The server's numbers are written wherever an application of the report is, and in the built-in tenant of a single deployment, which is where people read them.
        var tenants = owners.Select(static o => o.TenantId).ToHashSet();
        if (tenancy.BuiltInTenantId is { } builtIn)
        {
            tenants.Add(builtIn);
        }

        List<string> readOnly = [], warning = [];
        foreach (var id in tenants)
        {
            using var tenant = InTenant(id);
            var (over, near) = await ConflictRetry.RunAsync(scopes, (services, token) => services.GetRequiredService<OperatorReportService>().ApplyAsync(report, token), cancellationToken: cancellationToken).ConfigureAwait(false);
            readOnly.AddRange(over);
            warning.AddRange(near);
        }

        var known = owners.Select(static o => o.Slug).ToHashSet(StringComparer.Ordinal);
        return new ServerReportAnswer([.. slugs.Where(s => !known.Contains(s))], readOnly, warning);
    }

    /// <inheritdoc />
    public async Task<SourceFile?> OpenSourceAsync(Guid taskId, Guid claimToken, CancellationToken cancellationToken)
    {
        Guid tenantId;
        try
        {
            tenantId = await TenantOfAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        catch (EolentException)
        {
            return null;
        }

        // The scope lives as long as the stream: the endpoint disposes it with the stream.
        var scope = scopes.CreateAsyncScope();
        using var tenant = InTenant(tenantId);
        try
        {
            var opened = await scope.ServiceProvider.GetRequiredService<OperatorSourceService>().OpenAsync(taskId, claimToken, cancellationToken).ConfigureAwait(false);
            if (opened is null)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return opened with { Content = new ScopedStream(opened.Content, scope) };
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<int> EndLostAsync(CancellationToken cancellationToken)
    {
        var silentSince = time.GetUtcNow() - OperatorTask.LostAfter;
        if (start.At > silentSince)
        {
            return 0;
        }

        IReadOnlyList<Guid> silent;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            silent = await scope.ServiceProvider.GetRequiredService<IOperatorTaskStore>().SilentSinceAsync(silentSince, cancellationToken).ConfigureAwait(false);
        }

        var ended = 0;
        foreach (var id in silent)
        {
            // Looked at again in each attempt: a heartbeat or a result that came in the meantime wins.
            if (await RetryAsync((service, token) => service.EndLostAsync(id, silentSince, token), cancellationToken).ConfigureAwait(false))
            {
                LogLost(id);
                ended++;
            }
        }

        return ended;
    }

    private async Task<ClaimedTask?> TryClaimAsync(Guid taskId, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                return await InScopeAsync((service, token) => service.ClaimAsync(taskId, token), cancellationToken).ConfigureAwait(false);
            }
            catch (TaskRefusedException refusal)
            {
                LogRefused(taskId, refusal.Code);
                return await RetryAsync<ClaimedTask?>(
                    async (service, token) =>
                    {
                        await service.RefuseAsync(taskId, refusal.Code, token).ConfigureAwait(false);
                        return null;
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or UniqueViolationException)
        {
            // Another claim was first, or a person changed something the instructions are made of. The next call sees how it is now.
            return null;
        }
#pragma warning disable CA1031 // Whatever is wrong with one task must not keep the others waiting. It stays queued, and every call says so in the log.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogClaimFailed(exception, taskId);
            return null;
        }
    }

    // The tenant of the row, and the system as the one who acts: the audit log says that it was the operator.
    private static Both InTenant(Guid tenantId) => new(
        AmbientTenantContext.Use(tenantId),
        AmbientEventContext.Use(new EventContext(tenantId, ActorType.System, null) { ActorExtensions = new Dictionary<string, string> { ["x-component"] = "operator" } }));

    private async Task<Guid> TenantOfAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<EolentDbContext>().TenantOfAsync(taskId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        }
    }

    private async Task<T> InScopeAsync<T>(Func<OperatorTaskService, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await work(scope.ServiceProvider.GetRequiredService<OperatorTaskService>(), cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<T> RetryAsync<T>(Func<OperatorTaskService, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
        => ConflictRetry.RunAsync(scopes, (services, token) => work(services.GetRequiredService<OperatorTaskService>(), token), cancellationToken: cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The operator's task {TaskId} could not be started and has failed: {Code}")]
    private partial void LogRefused(Guid taskId, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "The operator's task {TaskId} could not be claimed; it stays in the queue")]
    private partial void LogClaimFailed(Exception exception, Guid taskId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The operator's task {TaskId} is lost: there was no heartbeat for two minutes")]
    private partial void LogLost(Guid taskId);

    // The file, and the scope that read the rows, are let go together when the answer is sent.
    private sealed class ScopedStream(System.IO.Stream inner, AsyncServiceScope scope) : System.IO.Stream
    {
        private bool _disposed;

        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override void Flush() => inner.Flush();

        public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await inner.DisposeAsync().ConfigureAwait(false);
                await scope.DisposeAsync().ConfigureAwait(false);
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                inner.Dispose();
                scope.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class Both(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            second.Dispose();
            first.Dispose();
        }
    }
}

/// <inheritdoc cref="ICleanUp" />
public sealed class CleanUp(IServiceScopeFactory scopes, IUploadFiles files, TimeProvider time) : ICleanUp
{
    /// <inheritdoc />
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var application in await WithContextAsync((context, token) => context.Set<HostedApplication>().Select(static e => e.Id).ToListAsync(token), cancellationToken).ConfigureAwait(false))
        {
            var unused = await ConflictRetry.RunAsync(scopes, (services, token) => services.GetRequiredService<RetentionService>().CleanAsync(application, token), cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var upload in unused)
            {
                files.Delete(upload);
            }
        }

        // What no row owns: left by a crash between the file and its row, in either order. A day old, so that no upload is under way.
        var old = files.OlderThan(time.GetUtcNow() - RetentionService.UnusedUploadKept);
        if (old.Count > 0)
        {
            var owned = await WithContextAsync((context, token) => context.WithFileAsync(old, token), cancellationToken).ConfigureAwait(false);
            foreach (var orphan in old.Except(owned))
            {
                files.Delete(orphan);
            }
        }

        // Last, and only when every application was cleaned: a clean-up that did not succeed is requested again above, so its record is not needed any more (R4).
        var before = time.GetUtcNow() - RetentionService.HistoryKept;
        await WithContextAsync(
            async (context, token) =>
            {
                await context.Set<Deployment>().Where(e => e.FinishedAt < before && e.LogTail != null).ExecuteUpdateAsync(static s => s.SetProperty(static e => e.LogTail, (string?)null), token).ConfigureAwait(false);
                return await context.Set<OperatorTask>().Where(e => e.FinishedAt < before).ExecuteDeleteAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> WithContextAsync<T>(Func<EolentDbContext, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await work(scope.ServiceProvider.GetRequiredService<EolentDbContext>(), cancellationToken).ConfigureAwait(false);
        }
    }
}
