using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Tasks;

/// <summary>The instructions of a task cannot be built, so it is to end as failed with this code. Nothing was saved, and the unit of work holds half of a claim: the end needs a new one.</summary>
public sealed class TaskRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TaskRefusedException()
        : this(OperatorTaskErrors.RequiredFailed)
    {
    }

    /// <summary>Creates the exception with the code of the refusal.</summary>
    public TaskRefusedException(string code)
        : base(code) => Code = code;

    /// <summary>Creates the exception with the code and the refusal itself.</summary>
    public TaskRefusedException(string code, Exception innerException)
        : base(code, innerException) => Code = code;

    /// <summary>Why.</summary>
    public string Code { get; }
}

/// <summary>
/// The life of a task, one step per unit of work (T1 to T6). What a task means for its record is the handler's business; that a claim, an end and everything that follows from it are saved together is decided here.
/// </summary>
public sealed class OperatorTaskService(
    IOperatorTaskStore tasks,
    IHostedApplicationStore applications,
    IEnumerable<IOperatorTaskHandler> handlers,
    SecretText text,
    IUnitOfWork unit,
    IIdGenerator ids,
    TimeProvider time) : IOperatorTasks
{
    /// <inheritdoc />
    public async Task<Guid> RequestAsync(Guid applicationId, string kind, Guid subjectId, Guid? requiresTaskId, CancellationToken cancellationToken)
    {
        _ = HandlerOf(kind);
        var application = await applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        var now = time.GetUtcNow();
        if (requiresTaskId is { } id)
        {
            var required = await tasks.FindAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
            if (required.HasEnded && required.State != TaskStates.Succeeded)
            {
                throw ApplicationErrors.Conflict(OperatorTaskErrors.RequiredFailed);
            }

            // Otherwise it could end now, find nothing that waits for it, and the new task would wait for ever.
            required.MarkRequired(now);
        }

        var task = new OperatorTask { Id = ids.NewId(), ApplicationId = applicationId, Server = application.Server, Kind = kind, SubjectId = subjectId, RequiresTaskId = requiresTaskId, CreatedAt = now, UpdatedAt = now };
        tasks.Add(task);
        return task.Id;
    }

    /// <summary>Claims a task and builds its instructions; null when it is not queued any more.</summary>
    /// <exception cref="TaskRefusedException">Its instructions cannot be built.</exception>
    public async Task<ClaimedTask?> ClaimAsync(Guid taskId, CancellationToken cancellationToken)
    {
        if (await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false) is not { State: TaskStates.Queued } task)
        {
            return null;
        }

        var token = ids.NewId();
        task.Start(token, time.GetUtcNow());
        object instructions;
        try
        {
            instructions = await UnlessOvertakenAsync(task, () => HandlerOf(task.Kind).StartAsync(Info(task), cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (EolentException refusal) when (refusal is not ConcurrencyConflictException)
        {
            throw new TaskRefusedException(refusal.Code, refusal);
        }

        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ClaimedTask(task.Id, token, task.Kind, task.ApplicationId, instructions);
    }

    /// <summary>Ends a queued task whose instructions cannot be built.</summary>
    public async Task RefuseAsync(Guid taskId, string code, CancellationToken cancellationToken)
    {
        if (await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false) is { State: TaskStates.Queued } task)
        {
            var now = time.GetUtcNow();
            task.Start(ids.NewId(), now);
            await EndUnlessOvertakenAsync(task, new OperatorTaskEnd(TaskOutcomes.Failed, code), now, cancellationToken).ConfigureAwait(false);
            await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A sign of life, with the step that was reached.</summary>
    public async Task<TaskHeartbeatAnswer> HeartbeatAsync(Guid taskId, TaskHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        if (heartbeat.Step is { } unknown && !DeploymentSteps.All.Contains(unknown))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/step")]);
        }

        var task = await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (task.State != TaskStates.Running || task.ClaimToken != heartbeat.ClaimToken)
        {
            throw ApplicationErrors.Conflict(OperatorTaskErrors.Ended);
        }

        task.Beat(time.GetUtcNow());
        if (heartbeat.Step is { } step)
        {
            await HandlerOf(task.Kind).StepAsync(Info(task), step, cancellationToken).ConfigureAwait(false);
        }

        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new TaskHeartbeatAnswer(task.CancelRequested);
    }

    /// <summary>The operator's result (T5). A repeat of the report that ended the task is accepted, because its answer may have been lost; anything else that comes late is refused.</summary>
    public async Task ReportAsync(Guid taskId, TaskReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Outcome is not (TaskOutcomes.Succeeded or TaskOutcomes.Failed or TaskOutcomes.Cancelled))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/outcome")]);
        }

        if (report.Outcome == TaskOutcomes.Failed ? !OperatorTaskErrors.IsCode(report.FailureCode) : report.FailureCode is not null)
        {
            throw new EolentValidationException([ValidationItem.Invalid("/failureCode")]);
        }

        var task = await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (task.ClaimToken == report.ClaimToken && task.State == report.Outcome)
        {
            return;
        }

        if (task.State != TaskStates.Running || task.ClaimToken != report.ClaimToken)
        {
            throw ApplicationErrors.Conflict(OperatorTaskErrors.Ended);
        }

        if (report.Outcome == TaskOutcomes.Cancelled && !task.CancelRequested)
        {
            // Nobody asked: the operator says why it stopped, which is a failure.
            throw new EolentValidationException([ValidationItem.Invalid("/outcome")]);
        }

        var log = await text.CleanAsync(task.ApplicationId, report.LogTail, cancellationToken).ConfigureAwait(false);
        var code = report.Outcome == TaskOutcomes.Cancelled ? OperatorTaskErrors.CancelledByPerson : report.FailureCode;
        await EndUnlessOvertakenAsync(task, new OperatorTaskEnd(report.Outcome, code, log, report.Result), time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends a task as lost, if it is still silent (T5).</summary>
    /// <returns>Whether it did.</returns>
    public async Task<bool> EndLostAsync(Guid taskId, DateTimeOffset silentSince, CancellationToken cancellationToken)
    {
        if (await tasks.FindAsync(taskId, cancellationToken).ConfigureAwait(false) is not { State: TaskStates.Running } task || task.HeartbeatAt >= silentSince)
        {
            return false;
        }

        await EndUnlessOvertakenAsync(task, new OperatorTaskEnd(TaskOutcomes.Lost, OperatorTaskErrors.Lost), time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Cancels a queued task and everything that waits for it, in the current unit of work.</summary>
    public Task CancelAsync(OperatorTask task, CancellationToken cancellationToken)
        => EndAsync(task, new OperatorTaskEnd(TaskOutcomes.Cancelled, OperatorTaskErrors.CancelledByPerson), time.GetUtcNow(), cancellationToken);

    // The task, its record, and what waited for it, down the chain (T3). A task that succeeded although somebody asked to stop it still stops what comes after it (D8).
    private async Task EndAsync(OperatorTask task, OperatorTaskEnd end, DateTimeOffset now, CancellationToken cancellationToken)
    {
        task.End(end.Outcome, end.FailureCode, now);
        await HandlerOf(task.Kind).EndAsync(Info(task), end, cancellationToken).ConfigureAwait(false);
        if (end.Outcome == TaskOutcomes.Succeeded && !task.CancelRequested)
        {
            return;
        }

        foreach (var waiting in await tasks.WaitingForAsync(task.Id, cancellationToken).ConfigureAwait(false))
        {
            if (!waiting.HasEnded)
            {
                await EndAsync(waiting, new OperatorTaskEnd(TaskOutcomes.Cancelled, OperatorTaskErrors.RequiredFailed, Required: end), now, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private Task<bool> EndUnlessOvertakenAsync(OperatorTask task, OperatorTaskEnd end, DateTimeOffset now, CancellationToken cancellationToken)
    {
        return UnlessOvertakenAsync(task, EndedAsync, cancellationToken);

        async Task<bool> EndedAsync()
        {
            await EndAsync(task, end, now, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    // The task and its record are read one after the other. If somebody saved both in between, the record does not fit and whatever the handler says about it means nothing: it is a lost race, and is treated as one.
    private async Task<T> UnlessOvertakenAsync<T>(OperatorTask task, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (ConcurrencyConflictException or OperationCanceledException))
        {
            if (await tasks.HasChangedAsync(task, cancellationToken).ConfigureAwait(false))
            {
                throw new ConcurrencyConflictException("The task changed while its record was read.", exception);
            }

            throw;
        }
    }

    private IOperatorTaskHandler HandlerOf(string kind)
        => handlers.SingleOrDefault(h => h.Kind == kind) ?? throw new InvalidOperationException($"No handler is registered for tasks of the kind {kind}.");

    private static OperatorTaskInfo Info(OperatorTask task) => new(task.Id, task.ApplicationId, task.Kind, task.SubjectId, task.ClaimedAt);
}
