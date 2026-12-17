using System;
using System.Collections.Generic;
using System.Linq;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>One build of one upload (R1 to R4). Once built it never changes, except that its images are given up one day.</summary>
public sealed class Release : ITenantScoped, IVersioned
{
    /// <summary>The longest end of a log that is kept.</summary>
    public const int LogLength = 64_000;

    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>1, 2, 3 per application.</summary>
    public int Number { get; init; }

    /// <summary>The source.</summary>
    public Guid UploadId { get; init; }

    /// <summary>One of <see cref="ReleaseStates"/>.</summary>
    public string State { get; private set; } = ReleaseStates.Waiting;

    /// <summary>The digest of the settings that were built into the web project (C6); null without a web project, and before the build.</summary>
    public string? WebSettingsDigest { get; private set; }

    /// <summary>The digest of the host's image.</summary>
    public string? HostImageDigest { get; private set; }

    /// <summary>The digest of the web project's image; null without one.</summary>
    public string? WebImageDigest { get; private set; }

    /// <summary>The latest migration in the database after its first successful deployment (R3).</summary>
    public string? LatestMigration { get; private set; }

    /// <summary>The files of the upload that the system did not use or changed when it built this release (U7): its own build files were used instead.</summary>
    public IReadOnlyList<string> DifferedFiles { get; private set; } = [];

    /// <summary>When the build started.</summary>
    public DateTimeOffset? BuildStartedAt { get; private set; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? BuildFinishedAt { get; private set; }

    /// <summary>Why the build failed (R2).</summary>
    public string? FailureCode { get; private set; }

    /// <summary>The end of the build log, without secrets. Not audited: it is the program's text, not a person's change.</summary>
    [AuditIgnore]
    public string? BuildLogTail { get; private set; }

    /// <summary>When it was requested.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The build starts with these values of the web project.</summary>
    public void StartBuild(string? webSettingsDigest, DateTimeOffset now)
    {
        Move(ReleaseStates.Building, now, ReleaseStates.Waiting);
        WebSettingsDigest = webSettingsDigest;
        BuildStartedAt = now;
    }

    /// <summary>The images are there.</summary>
    public void FinishBuild(string hostImageDigest, string? webImageDigest, string? log, IReadOnlyList<string>? differedFiles, DateTimeOffset now)
    {
        Move(ReleaseStates.Built, now, ReleaseStates.Building);
        (HostImageDigest, WebImageDigest, BuildLogTail, BuildFinishedAt) = (hostImageDigest, webImageDigest, log, now);
        DifferedFiles = differedFiles is null ? [] : [.. differedFiles.Take(SourceUpload.MaxUnusedFiles)];
    }

    /// <summary>The build failed, or could not start.</summary>
    public void Fail(string failureCode, string? log, DateTimeOffset now)
    {
        Move(ReleaseStates.Failed, now, ReleaseStates.Waiting, ReleaseStates.Building);
        (FailureCode, BuildLogTail, BuildFinishedAt) = (failureCode, log, now);
    }

    /// <summary>Nobody wants it any more.</summary>
    public void Cancel(string? log, DateTimeOffset now)
    {
        Move(ReleaseStates.Cancelled, now, ReleaseStates.Waiting, ReleaseStates.Building);
        BuildLogTail = log;
        BuildFinishedAt = BuildStartedAt is null ? null : now;
    }

    /// <summary>Its images are given up: it cannot be deployed any more (R4).</summary>
    public void Prune(DateTimeOffset now) => Move(ReleaseStates.Pruned, now, ReleaseStates.Built);

    /// <summary>It runs. Only its first successful deployment says which migration it knows.</summary>
    public void MarkDeployed(string? latestMigration, DateTimeOffset now)
    {
        LatestMigration ??= latestMigration;
        UpdatedAt = now;
    }

    private void Move(string to, DateTimeOffset now, params string[] from)
    {
        if (Array.IndexOf(from, State) < 0)
        {
            throw new InvalidOperationException($"A release that is {State} cannot become {to}.");
        }

        State = to;
        UpdatedAt = now;
    }
}

/// <summary>The states of a release (PRD, section 5).</summary>
public static class ReleaseStates
{
    /// <summary>Waits for its build.</summary>
    public const string Waiting = "Waiting";

    /// <summary>Is being built.</summary>
    public const string Building = "Building";

    /// <summary>Can be deployed.</summary>
    public const string Built = "Built";

    /// <summary>The build failed.</summary>
    public const string Failed = "Failed";

    /// <summary>The build was cancelled.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary>Its images are gone.</summary>
    public const string Pruned = "Pruned";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Waiting, Building, Built, Failed, Cancelled, Pruned];
}
