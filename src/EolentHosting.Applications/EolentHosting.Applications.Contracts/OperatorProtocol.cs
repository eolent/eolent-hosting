using System;
using System.Collections.Generic;
using System.Text.Json;

namespace EolentHosting.Applications.Contracts;

// What the operator and the Console say to each other over the internal API (PRD, T4 to T7; modules, section 4). Instructions are closed sets of named fields: never a path, a command or Compose text.
// No record here prints a secret: those that hold one have a ToString of their own.

/// <summary>The operator asks for work.</summary>
/// <param name="Server">The server it works on.</param>
public sealed record ClaimRequest(string? Server);

/// <summary>The work it gets.</summary>
/// <param name="TaskId">The task.</param>
/// <param name="ClaimToken">To be sent with every heartbeat and with the result.</param>
/// <param name="Kind">What to do; one of <see cref="TaskKinds"/> or a kind of another module.</param>
/// <param name="ApplicationId">The application.</param>
/// <param name="Instructions">How, in the form of the kind.</param>
public sealed record ClaimedTask(Guid TaskId, Guid ClaimToken, string Kind, Guid ApplicationId, object Instructions)
{
    /// <summary>Does not print the instructions.</summary>
    public override string ToString() => $"ClaimedTask {{ TaskId = {TaskId}, Kind = {Kind} }}";
}

/// <summary>The operator is still at it.</summary>
/// <param name="ClaimToken">From the claim.</param>
/// <param name="Step">The step it is at, if the kind has steps.</param>
public sealed record TaskHeartbeat(Guid ClaimToken, string? Step = null);

/// <summary>The answer to a heartbeat.</summary>
/// <param name="CancelRequested">Stop, and report the outcome <c>Cancelled</c>.</param>
public sealed record TaskHeartbeatAnswer(bool CancelRequested);

/// <summary>How the work ended.</summary>
/// <param name="ClaimToken">From the claim.</param>
/// <param name="Outcome"><c>Succeeded</c>, <c>Failed</c> or, when the Console asked for it, <c>Cancelled</c>.</param>
/// <param name="FailureCode">A stable code in three parts, required when it failed.</param>
/// <param name="LogTail">The end of the log, every secret already replaced by its name.</param>
/// <param name="Result">What the kind reports: <see cref="BuildResult"/>, <see cref="DeployResult"/> or nothing.</param>
public sealed record TaskReport(Guid ClaimToken, string? Outcome, string? FailureCode = null, string? LogTail = null, JsonElement? Result = null)
{
    /// <summary>Does not print the log.</summary>
    public override string ToString() => $"TaskReport {{ Outcome = {Outcome}, FailureCode = {FailureCode} }}";
}

/// <summary>The kinds of tasks of this module.</summary>
public static class TaskKinds
{
    /// <summary>Make the images of a release: <see cref="BuildInstructions"/>, <see cref="BuildResult"/>.</summary>
    public const string Build = "release.build";

    /// <summary>Migrate, start and confirm a release: <see cref="DeployInstructions"/>, <see cref="DeployResult"/>.</summary>
    public const string Deploy = "deployment.run";

    /// <summary>Start what was stopped: <see cref="ApplicationInstructions"/>.</summary>
    public const string Start = "application.start";

    /// <summary>Stop and keep everything: <see cref="ApplicationInstructions"/>.</summary>
    public const string Stop = "application.stop";

    /// <summary>Delete the images that no kept release needs: <see cref="PruneInstructions"/>.</summary>
    public const string Prune = "releases.prune";

    /// <summary>Take an application off the server for good (A5): <see cref="RemoveInstructions"/>.</summary>
    public const string Remove = "application.remove";

    /// <summary>Make the proxy serve exactly these addresses (N1, N4, N5): <see cref="RoutingInstructions"/>. The table is the whole one, made when the task is claimed, so a task that runs late is still right.</summary>
    public const string Routing = "routing.apply";

    /// <summary>Look whether the own domains of an application lead to this server (N3): <see cref="DomainCheckInstructions"/>, <see cref="DomainCheckResult"/>.</summary>
    public const string DomainCheck = "domains.check";

    /// <summary>Make the egress proxy let closed applications reach exactly these hosts (egress block plan): <see cref="EgressInstructions"/>. The list is the whole one, made when the task is claimed.</summary>
    public const string Egress = "egress.apply";
}

/// <summary>The values that are built into the web project (C6). None is a secret.</summary>
/// <param name="Authority">The issuer of the identity provider.</param>
/// <param name="ClientId">The client of the web project.</param>
/// <param name="Scope">Its scopes.</param>
public sealed record WebSettings(string? Authority, string? ClientId, string? Scope);

/// <summary>How to build a release (R1).</summary>
/// <param name="Application">The short name.</param>
/// <param name="Release">The number of the release.</param>
/// <param name="UploadId">The source.</param>
/// <param name="Sha256">Its checksum.</param>
/// <param name="Web">What is built into the web project; null when there is none.</param>
public sealed record BuildInstructions(string Application, int Release, Guid UploadId, string Sha256, WebSettings? Web);

/// <summary>What was built.</summary>
/// <param name="HostImageDigest"><c>sha256:</c> and 64 hexadecimal digits.</param>
/// <param name="WebImageDigest">The same for the web project, when there is one.</param>
/// <param name="DifferedFiles">U7: the files of the upload that the system did not use or changed (its own Dockerfiles and the like were built instead); null when not reported. A file is named by its path; the <c>deploy</c> folder, which is removed as a whole, is one entry with a trailing slash (<c>deploy/</c>).</param>
public sealed record BuildResult(string? HostImageDigest, string? WebImageDigest = null, IReadOnlyList<string>? DifferedFiles = null);

/// <summary>How to run a release. The only instructions that hold secrets.</summary>
/// <param name="Application">The short name.</param>
/// <param name="Release">The number of the release.</param>
/// <param name="PreviousRelease">The number of the one that runs now; null at first.</param>
/// <param name="HostImageDigest">The image of the host, as built.</param>
/// <param name="WebImageDigest">The image of the web project; null without one.</param>
/// <param name="TenancyMode">The tenancy mode.</param>
/// <param name="SignInMode">The sign-in mode.</param>
/// <param name="MemoryMegabytes">The memory limit of the host.</param>
/// <param name="Settings">The settings by name.</param>
/// <param name="Secrets">The secrets by name.</param>
/// <param name="Egress"><c>open</c> or <c>closed</c>: whether the application may reach the internet (egress block plan). An operator that does not know the field treats the application as open.</param>
public sealed record DeployInstructions(
    string Application,
    int Release,
    int? PreviousRelease,
    string HostImageDigest,
    string? WebImageDigest,
    string TenancyMode,
    string SignInMode,
    int MemoryMegabytes,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyDictionary<string, string> Secrets,
    string Egress = "open")
{
    /// <summary>Does not print the values.</summary>
    public override string ToString() => $"DeployInstructions {{ Application = {Application}, Release = {Release} }}";
}

/// <summary>What a deployment did. Reported when it succeeded and, as far as known, when it failed.</summary>
/// <param name="MigrationsApplied">Whether the database was changed (D5).</param>
/// <param name="LatestMigration">The latest migration in the database afterwards (R3).</param>
/// <param name="RestoredPrevious">Whether the release before it was started again (D5).</param>
/// <param name="InterruptionMilliseconds">How long the application did not answer (D6).</param>
public sealed record DeployResult(bool? MigrationsApplied = null, string? LatestMigration = null, bool RestoredPrevious = false, int? InterruptionMilliseconds = null);

/// <summary>Which application, and which release of it, to start or stop (A4).</summary>
/// <param name="Application">The short name.</param>
/// <param name="Release">The number of the release that was deployed last.</param>
public sealed record ApplicationInstructions(string Application, int Release);

/// <summary>Which application to take off the server (A5): the containers, the database and its login, the volumes and every image go.</summary>
/// <param name="Application">The short name.</param>
public sealed record RemoveInstructions(string Application);

/// <summary>Which images to keep (R4). Every other image of the application goes, so a run that failed is made good by the next one.</summary>
/// <param name="Application">The short name.</param>
/// <param name="KeepReleases">The numbers of the releases whose images stay.</param>
public sealed record PruneInstructions(string Application, IReadOnlyList<int> KeepReleases);

/// <summary>What the operator says about one application (T10, T12).</summary>
/// <param name="Application">The short name.</param>
/// <param name="State">One of the observed states of the PRD, section 5.</param>
/// <param name="DatabaseBytes">The size of its database; null when it was not measured.</param>
/// <param name="KeyRingBytes">The size of its key ring; null when it was not measured.</param>
public sealed record ReportedApplication(string? Application, string? State, long? DatabaseBytes = null, long? KeyRingBytes = null);

/// <summary>The operator's report, every 15 seconds (T10, T12). No log text, no value.</summary>
/// <param name="Server">The server.</param>
/// <param name="ReportedAt">The operator's own time; an older report than the one kept is ignored.</param>
/// <param name="MemoryTotalBytes">The server's memory.</param>
/// <param name="MemoryFreeBytes">Its free part.</param>
/// <param name="LimitsMegabytes">The sum of the memory limits of what it has started.</param>
/// <param name="Applications">What runs.</param>
public sealed record ServerReportRequest(string? Server, DateTimeOffset? ReportedAt, long? MemoryTotalBytes, long? MemoryFreeBytes, int? LimitsMegabytes, IReadOnlyList<ReportedApplication>? Applications);

/// <summary>The answer to a report.</summary>
/// <param name="Unknown">The short names it does not know; they were ignored and nothing was created.</param>
/// <param name="ReadOnly">The applications whose database is larger than its limit (A8): the operator switches these to read-only and every other one back to writable.</param>
/// <param name="Warning">The applications whose database is at 80% of its limit or more (A8).</param>
public sealed record ServerReportAnswer(IReadOnlyList<string> Unknown, IReadOnlyList<string>? ReadOnly = null, IReadOnlyList<string>? Warning = null);

/// <summary>The source of a build, as the operator gets it (T9, T11).</summary>
/// <param name="Content">The archive. The caller disposes it.</param>
/// <param name="Sha256">Its checksum, lower-case hexadecimal digits.</param>
/// <param name="Bytes">Its size.</param>
public sealed record SourceFile(System.IO.Stream Content, string Sha256, long Bytes);

/// <summary>One address that the proxy serves.</summary>
/// <param name="Host">The host name in lower case.</param>
/// <param name="Application">The application's short name; the upstream is named after it.</param>
/// <param name="Upstream"><c>web</c> when the application has a web project, else <c>host</c>.</param>
/// <param name="RedirectTo">When set, the host only redirects to this one, the primary address (N5).</param>
public sealed record RouteInstruction(string Host, string Application, string Upstream, string? RedirectTo);

/// <summary>What the proxy serves: every route of every running application.</summary>
/// <param name="Routes">The routes, sorted by host.</param>
public sealed record RoutingInstructions(IReadOnlyList<RouteInstruction> Routes);

/// <summary>The own domains to look at (N3).</summary>
/// <param name="Hosts">The host names.</param>
public sealed record DomainCheckInstructions(IReadOnlyList<string> Hosts);

/// <summary>What was found for one host.</summary>
/// <param name="Host">The host name.</param>
/// <param name="Resolves">Whether it leads to this server.</param>
/// <param name="Note">When it does not: what was found and what is expected (no secret, at most 300 characters).</param>
public sealed record DomainChecked(string Host, bool Resolves, string? Note);

/// <summary>The answer to <see cref="DomainCheckInstructions"/>.</summary>
/// <param name="Hosts">One entry per host asked for.</param>
public sealed record DomainCheckResult(IReadOnlyList<DomainChecked> Hosts);

/// <summary>The hosts that closed applications may reach (egress block plan).</summary>
/// <param name="Hosts">Exact host names in lower case, sorted, without duplicates; each one valid.</param>
public sealed record EgressInstructions(IReadOnlyList<string> Hosts);
