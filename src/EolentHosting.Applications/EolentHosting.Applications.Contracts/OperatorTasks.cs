using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Applications.Contracts;

/// <summary>A task as its owner sees it.</summary>
/// <param name="Id">The task.</param>
/// <param name="ApplicationId">The application it is for.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="SubjectId">The record of the owning module it is for.</param>
/// <param name="ClaimedAt">When the operator claimed it; null when it ends without ever having been claimed.</param>
public sealed record OperatorTaskInfo(Guid Id, Guid ApplicationId, string Kind, Guid SubjectId, DateTimeOffset? ClaimedAt);

/// <summary>How a task ended.</summary>
/// <param name="Outcome">One of <see cref="TaskOutcomes"/>.</param>
/// <param name="FailureCode">Why, unless it succeeded.</param>
/// <param name="LogTail">The end of the log, every secret value of the application replaced by its name. It can be stored.</param>
/// <param name="Result">What the operator reported about it, in the form the kind defines.</param>
/// <param name="Required">Set when the task was cancelled because another one had to succeed first: how that one ended (T3).</param>
public sealed record OperatorTaskEnd(string Outcome, string? FailureCode = null, string? LogTail = null, JsonElement? Result = null, OperatorTaskEnd? Required = null);

/// <summary>How a task can end.</summary>
public static class TaskOutcomes
{
    /// <summary>Done.</summary>
    public const string Succeeded = "Succeeded";

    /// <summary>Not done.</summary>
    public const string Failed = "Failed";

    /// <summary>Stopped on request, or never started.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary>The operator went silent. Never reported by it, and what it did is unknown (T6).</summary>
    public const string Lost = "Lost";
}

/// <summary>Puts work for the operator into the one queue every module uses (T1, T8).</summary>
public interface IOperatorTasks
{
    /// <summary>
    /// Adds a task to the current unit of work, so the caller's own record and the task are saved together. It fails when the application does not exist, when no handler is registered for the kind,
    /// or when <paramref name="requiresTaskId"/> has already ended without success.
    /// </summary>
    /// <returns>The task's id.</returns>
    Task<Guid> RequestAsync(Guid applicationId, string kind, Guid subjectId, Guid? requiresTaskId, CancellationToken cancellationToken);
}

/// <summary>
/// The owner of a kind of task (T8). Each method runs in the unit of work that changes the task: it changes tracked records and publishes events, and <b>does not commit</b>. It can run again from a fresh
/// read when the save loses against another change.
/// </summary>
public interface IOperatorTaskHandler
{
    /// <summary>The kind it handles.</summary>
    string Kind { get; }

    /// <summary>
    /// An operator claims the task: builds its instructions from the current records (T4). They may hold secrets and are never stored. A typed refusal (an <c>EolentException</c>) means that the work cannot be
    /// done: the task then fails with its code.
    /// </summary>
    Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken);

    /// <summary>The operator reached a step.</summary>
    Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken);

    /// <summary>The task ended, in whatever way: applies the result to the owner's record.</summary>
    Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken);
}
