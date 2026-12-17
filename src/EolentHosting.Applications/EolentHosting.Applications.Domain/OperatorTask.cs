using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>One piece of work for the operator (T1). Its version lets only one of two claims be saved (T4), and a unique index allows one running task per application (T2).</summary>
public sealed class OperatorTask : ITenantScoped, IVersioned
{
    /// <summary>A running task without a heartbeat for this long is lost (T5).</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(2);

    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application the work is for.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The server, copied from the application.</summary>
    public string Server { get; init; } = string.Empty;

    /// <summary>What is to be done; the module that owns the kind handles it (T8).</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The record the work is for, in the module that owns the kind.</summary>
    public Guid SubjectId { get; init; }

    /// <summary>The task that must succeed first (T3).</summary>
    public Guid? RequiresTaskId { get; init; }

    /// <summary>One of <see cref="TaskStates"/>.</summary>
    public string State { get; private set; } = TaskStates.Queued;

    /// <summary>New for every claim; a heartbeat and the result must carry it (T5).</summary>
    public Guid? ClaimToken { get; private set; }

    /// <summary>When it was claimed.</summary>
    public DateTimeOffset? ClaimedAt { get; private set; }

    /// <summary>The last sign of life.</summary>
    public DateTimeOffset? HeartbeatAt { get; private set; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Somebody asked to stop it; the next heartbeat tells the operator (D8).</summary>
    public bool CancelRequested { get; private set; }

    /// <summary>Why it did not succeed.</summary>
    public string? FailureCode { get; private set; }

    /// <summary>When it was requested: the order of the queue.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether nothing about it changes any more.</summary>
    public bool HasEnded => State is not (TaskStates.Queued or TaskStates.Running);

    /// <summary>An operator takes it.</summary>
    public void Start(Guid claimToken, DateTimeOffset now)
    {
        ThrowUnless(State == TaskStates.Queued, TaskStates.Running);
        State = TaskStates.Running;
        ClaimToken = claimToken;
        ClaimedAt = HeartbeatAt = UpdatedAt = now;
    }

    /// <summary>The operator is still at it.</summary>
    public void Beat(DateTimeOffset now)
    {
        ThrowUnless(State == TaskStates.Running, "a heartbeat");
        HeartbeatAt = UpdatedAt = now;
    }

    /// <summary>Asks the operator to stop.</summary>
    public void RequestCancel(DateTimeOffset now)
    {
        ThrowUnless(State == TaskStates.Running, "a request to stop");
        CancelRequested = true;
        UpdatedAt = now;
    }

    /// <summary>Another task now depends on this one. Writing the row makes that and the end of this task exclude each other: one of the two is saved, the other sees it.</summary>
    public void MarkRequired(DateTimeOffset now) => UpdatedAt = now;

    /// <summary>It ends. A queued task can only be cancelled.</summary>
    public void End(string state, string? failureCode, DateTimeOffset now)
    {
        ThrowUnless(!HasEnded && (State == TaskStates.Running || state == TaskStates.Cancelled), state);
        State = state;
        FailureCode = failureCode;
        FinishedAt = UpdatedAt = now;
    }

    private void ThrowUnless(bool allowed, string what)
    {
        if (!allowed)
        {
            throw new InvalidOperationException($"A task that is {State} cannot become or take {what}.");
        }
    }
}

/// <summary>The states of a task (PRD, section 5).</summary>
public static class TaskStates
{
    /// <summary>Waits for an operator.</summary>
    public const string Queued = "Queued";

    /// <summary>An operator works on it.</summary>
    public const string Running = "Running";

    /// <summary>Done.</summary>
    public const string Succeeded = "Succeeded";

    /// <summary>Not done, and the operator said why.</summary>
    public const string Failed = "Failed";

    /// <summary>Not done, because nobody wants it any more or what it needs did not succeed.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary>The operator went silent; how it ended is unknown (T6).</summary>
    public const string Lost = "Lost";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Queued, Running, Succeeded, Failed, Cancelled, Lost];

    /// <summary>Those after which nothing changes.</summary>
    public static readonly string[] Final = [Succeeded, Failed, Cancelled, Lost];
}
