using System;
using System.Collections.Generic;
using System.Linq;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>When a step of a deployment began and ended (D9).</summary>
/// <param name="Step">One of <see cref="DeploymentSteps"/>.</param>
/// <param name="StartedAt">When it began.</param>
/// <param name="FinishedAt">When it ended; null while it runs.</param>
public sealed record StepTime(string Step, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>One attempt to make a release the running one (D1, D2, D8, D9).</summary>
public sealed class Deployment : ITenantScoped, IVersioned
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>What is deployed.</summary>
    public Guid ReleaseId { get; init; }

    /// <summary>What ran when this one started.</summary>
    public Guid? PreviousReleaseId { get; private set; }

    /// <summary>One of <see cref="DeploymentReasons"/>.</summary>
    public string Reason { get; init; } = DeploymentReasons.Deploy;

    /// <summary>One of <see cref="DeploymentStates"/>.</summary>
    public string State { get; private set; } = DeploymentStates.Waiting;

    /// <summary>The last step reached, one of <see cref="DeploymentSteps"/>.</summary>
    [AuditIgnore]
    public string? Step { get; private set; }

    /// <summary>The times of the steps so far.</summary>
    [AuditIgnore]
    public IReadOnlyList<StepTime> StepTimes { get; private set; } = [];

    /// <summary>Who asked; null for the system.</summary>
    public string? RequestedBySubject { get; init; }

    /// <summary>When the first of its tasks was claimed.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>How long the application did not answer (D6).</summary>
    public int? InterruptionMilliseconds { get; private set; }

    /// <summary>Whether the database was changed (D4, D5); null while unknown.</summary>
    public bool? MigrationsApplied { get; private set; }

    /// <summary>D7: the person confirmed that the migrations that are newer than the release only added things. Recorded with the deployment; false when none was asked for.</summary>
    public bool MigrationsConfirmedAdditive { get; init; }

    /// <summary>Whether the release before it was started again (D5).</summary>
    public bool RestoredPrevious { get; private set; }

    /// <summary>Why it failed.</summary>
    public string? FailureCode { get; private set; }

    /// <summary>The end of its log, without secrets. Not audited: it is the program's text, not a person's change.</summary>
    [AuditIgnore]
    public string? LogTail { get; private set; }

    /// <summary>When it was requested.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Whether nothing about it changes any more.</summary>
    public bool HasEnded => State is not (DeploymentStates.Waiting or DeploymentStates.Running);

    /// <summary>The first of its tasks was claimed.</summary>
    public void Start(Guid? previousReleaseId, DateTimeOffset now)
    {
        if (State != DeploymentStates.Waiting)
        {
            throw new InvalidOperationException($"A deployment that is {State} cannot start.");
        }

        State = DeploymentStates.Running;
        PreviousReleaseId = previousReleaseId;
        StartedAt = UpdatedAt = now;
    }

    /// <summary>It reached a step. The same one again changes nothing.</summary>
    public void Reach(string step, DateTimeOffset now)
    {
        if (State == DeploymentStates.Running && step != Step)
        {
            StepTimes = [.. Closed(now), new StepTime(step, now, null)];
            Step = step;
            UpdatedAt = now;
        }
    }

    /// <summary>The release runs.</summary>
    public void Succeed(bool migrationsApplied, int? interruptionMilliseconds, string? log, DateTimeOffset now)
    {
        End(DeploymentStates.Succeeded, log, now);
        (MigrationsApplied, InterruptionMilliseconds) = (migrationsApplied, interruptionMilliseconds);
    }

    /// <summary>It did not work, and what that did is known as far as it was reported.</summary>
    public void Fail(string failureCode, bool? migrationsApplied, bool restoredPrevious, int? interruptionMilliseconds, string? log, DateTimeOffset now)
    {
        End(DeploymentStates.Failed, log, now);
        (FailureCode, MigrationsApplied, RestoredPrevious, InterruptionMilliseconds) = (failureCode, migrationsApplied, restoredPrevious, interruptionMilliseconds);
    }

    /// <summary>It ends without a result: <see cref="DeploymentStates.Cancelled"/>, <see cref="DeploymentStates.Superseded"/> or <see cref="DeploymentStates.Lost"/>.</summary>
    public void Abandon(string state, DateTimeOffset now) => End(state, null, now);

    private void End(string state, string? log, DateTimeOffset now)
    {
        if (HasEnded)
        {
            throw new InvalidOperationException($"A deployment that is {State} cannot become {state}.");
        }

        StepTimes = Closed(now);
        State = state;
        LogTail = log;
        FinishedAt = UpdatedAt = now;
    }

    private StepTime[] Closed(DateTimeOffset now) => [.. StepTimes.Select(s => s.FinishedAt is null ? s with { FinishedAt = now } : s)];
}

/// <summary>The states of a deployment (PRD, section 5).</summary>
public static class DeploymentStates
{
    /// <summary>None of its tasks was claimed yet.</summary>
    public const string Waiting = "Waiting";

    /// <summary>Under way, the build included.</summary>
    public const string Running = "Running";

    /// <summary>The release runs.</summary>
    public const string Succeeded = "Succeeded";

    /// <summary>It did not work.</summary>
    public const string Failed = "Failed";

    /// <summary>A person stopped it before anything on the server changed.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary>A newer request took its place (D2).</summary>
    public const string Superseded = "Superseded";

    /// <summary>The operator went silent; how it ended is unknown (T6).</summary>
    public const string Lost = "Lost";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Waiting, Running, Succeeded, Failed, Cancelled, Superseded, Lost];

    /// <summary>Those after which nothing changes.</summary>
    public static readonly string[] Final = [Succeeded, Failed, Cancelled, Superseded, Lost];
}

/// <summary>Why something is deployed (D9).</summary>
public static class DeploymentReasons
{
    /// <summary>A new or newer release.</summary>
    public const string Deploy = "Deploy";

    /// <summary>An earlier release than the running one.</summary>
    public const string Rollback = "Rollback";

    /// <summary>The running release again, with changed values (C5).</summary>
    public const string ChangedSettings = "Settings";

    /// <summary>An application brought in from an export.</summary>
    public const string Import = "Import";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Deploy, Rollback, ChangedSettings, Import];
}

/// <summary>The steps of a deployment (D3), in their order.</summary>
public static class DeploymentSteps
{
    /// <summary>The images are made.</summary>
    public const string Build = "Build";

    /// <summary>The database is copied.</summary>
    public const string Backup = "Backup";

    /// <summary>The migrations run.</summary>
    public const string Migrate = "Migrate";

    /// <summary>The new version is started.</summary>
    public const string Start = "Start";

    /// <summary>It is asked whether it is ready.</summary>
    public const string Confirm = "Confirm";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Build, Backup, Migrate, Start, Confirm];
}
