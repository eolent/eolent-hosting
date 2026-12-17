using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Tasks;

/// <summary>The tasks of the current tenant, tracked unless it says otherwise.</summary>
public interface IOperatorTaskStore
{
    /// <summary>One task, also one that is not saved yet; or null.</summary>
    Task<OperatorTask?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Whether somebody saved another version of the task after it was read here.</summary>
    Task<bool> HasChangedAsync(OperatorTask task, CancellationToken cancellationToken);

    /// <summary>The tasks for these records that have not ended.</summary>
    Task<IReadOnlyList<OperatorTask>> OpenForAsync(IReadOnlyCollection<Guid> subjectIds, CancellationToken cancellationToken);

    /// <summary>The queued tasks of an application, oldest first.</summary>
    Task<IReadOnlyList<OperatorTask>> QueuedAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The state of the task of this kind that was requested last for an application, or null when there is none.</summary>
    Task<string?> LastStateAsync(Guid applicationId, string kind, CancellationToken cancellationToken);

    /// <summary>The queued tasks that wait for this one.</summary>
    Task<IReadOnlyList<OperatorTask>> WaitingForAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>The running tasks whose last sign of life is older.</summary>
    Task<IReadOnlyList<Guid>> SilentSinceAsync(DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>A page of the tasks of an application, newest first, not tracked.</summary>
    Task<ListPage<OperatorTask>> ListAsync(Guid applicationId, int limit, ListPosition? after, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new task.</summary>
    void Add(OperatorTask task);
}

/// <summary>
/// The operator's side of the queue. A call has no tenant of its own: it is taken from the task, and the work runs as the system in that tenant (modules, section 8). Each call is complete: it saves, and repeats
/// itself when another change was saved first.
/// </summary>
public interface IOperatorDispatcher
{
    /// <summary>Claims the oldest task of the server that may run now, or null when there is none (T2 to T4).</summary>
    Task<ClaimedTask?> ClaimAsync(string server, CancellationToken cancellationToken);

    /// <summary>Records a sign of life (T5).</summary>
    Task<TaskHeartbeatAnswer> HeartbeatAsync(Guid taskId, TaskHeartbeat heartbeat, CancellationToken cancellationToken);

    /// <summary>Records how a task ended. The same report again is accepted and changes nothing.</summary>
    Task ReportAsync(Guid taskId, TaskReport report, CancellationToken cancellationToken);

    /// <summary>Takes the operator's report (T10, T12): the applications of it that exist, in the tenant of each, and the server in each of those tenants and in the built-in one. The answer names the short names that exist nowhere, and the databases over their limit and at 80% of it (T15).</summary>
    Task<ServerReportAnswer> ReportAsync(ServerReportRequest report, CancellationToken cancellationToken);

    /// <summary>Opens the source of a build for the operator that holds its running task (T9, T11), or returns null for anything else.</summary>
    Task<SourceFile?> OpenSourceAsync(Guid taskId, Guid claimToken, CancellationToken cancellationToken);

    /// <summary>Ends the silent tasks of the current tenant as lost (T5).</summary>
    /// <returns>How many.</returns>
    Task<int> EndLostAsync(CancellationToken cancellationToken);
}
