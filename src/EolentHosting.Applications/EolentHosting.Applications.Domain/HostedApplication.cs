using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>One Eolent application that this installation runs (PRD, A1 to A6). The class is not called <c>Application</c>, because that is the name of a layer of every module.</summary>
public sealed class HostedApplication : ITenantScoped, IVersioned
{
    /// <summary>The smallest memory limit of a host, in MB.</summary>
    public const int MinMemoryMegabytes = 128;

    /// <summary>The largest memory limit of a host, in MB.</summary>
    public const int MaxMemoryMegabytes = 16384;

    /// <summary>The smallest size limit of a database, in MB (A8).</summary>
    public const int MinDatabaseMegabytes = 100;

    /// <summary>The largest size limit of a database, in MB (1 TB).</summary>
    public const int MaxDatabaseMegabytes = 1_048_576;

    /// <summary>The size limit of a database when nobody chose one (A8): 5 GB.</summary>
    public const int DefaultDatabaseMegabytes = 5120;

    /// <summary>The only server of this product; the column exists because a task names its server (T4).</summary>
    public const string MainServer = "main";

    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it and never lets it change.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The short name (A1). It never changes: the database and the volumes are named after it.</summary>
    public string Slug { get; init; } = string.Empty;

    /// <summary>The server it runs on.</summary>
    public string Server { get; init; } = MainServer;

    /// <summary>One of <see cref="TenancyModes"/>.</summary>
    public string TenancyMode { get; private set; } = TenancyModes.OneOrganisation;

    /// <summary>One of <see cref="SignInModes"/>.</summary>
    public string SignInMode { get; private set; } = SignInModes.Oidc;

    /// <summary>The project at the identity provider that this application's sign-in client lives in; null unless the sign-in mode is <see cref="SignInModes.Hosted"/>.</summary>
    public string? SignInProjectId { get; private set; }

    /// <summary>The id of the application's web client at the identity provider (the <c>WEB_CLIENT_ID</c>); null unless hosted.</summary>
    public string? SignInClientId { get; private set; }

    /// <summary>When the client and project were confirmed deleted at the identity provider after the application was removed; null while they may still exist.</summary>
    public DateTimeOffset? SignInClientDeletedAt { get; private set; }

    /// <summary>The memory limit of the host (A6).</summary>
    public int MemoryMegabytes { get; set; }

    /// <summary>The size limit of its database (A8), in MB. Above it the database is read-only.</summary>
    public int DatabaseMegabytes { get; set; } = DefaultDatabaseMegabytes;

    /// <summary>Whether its containers may reach the internet: one of <see cref="EgressModes"/>. Set from its plan; a change takes effect with the next deployment.</summary>
    public string Egress { get; private set; } = EgressModes.Open;

    /// <summary>What people want, one of <see cref="WantedStates"/> (A3).</summary>
    public string WantedState { get; private set; } = WantedStates.Stopped;

    /// <summary>What the operator last reported, one of <see cref="ObservedStates"/> (A3).</summary>
    public string ObservedState { get; private set; } = ObservedStates.None;

    /// <summary>When the operator reported it.</summary>
    public DateTimeOffset? ObservedAt { get; private set; }

    /// <summary>The size of its database in the last report (A8), in bytes.</summary>
    public long? DatabaseBytes { get; private set; }

    /// <summary>The size of its key ring in the last report, in bytes.</summary>
    public long? KeyRingBytes { get; private set; }

    /// <summary>The release that runs, or ran last; null before the first successful deployment.</summary>
    public Guid? CurrentReleaseId { get; private set; }

    /// <summary>When a setting or secret last changed (C5). Every such change writes it, so two changes at once cannot both be saved: the version of this row is what keeps a name from being a setting and a secret.</summary>
    public DateTimeOffset? SettingsChangedAt { get; private set; }

    /// <summary>When the instructions of the last successful deployment were built; null before the first one.</summary>
    public DateTimeOffset? SettingsDeployedAt { get; private set; }

    /// <summary>When the removal finished.</summary>
    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token and the version the API shows; the data layer sets it on every change. Not audited: it changes with every change.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change: kept out of the change sets of the audit entries.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The modes are fixed by the first deployment (A2): the database was made for them.</summary>
    public bool ModesAreFixed => SettingsDeployedAt is not null;

    /// <summary>A removed application is history: nothing about it changes any more.</summary>
    public bool IsRemoved => WantedState == WantedStates.Removed;

    /// <summary>A changed value waits for the next deployment (C5). Before the first one nothing runs, so nothing is behind.</summary>
    public bool HasUndeployedChanges => SettingsDeployedAt is { } deployed && SettingsChangedAt is { } changed && changed > deployed;

    /// <summary>Sets the modes. The caller has checked the values and <see cref="ModesAreFixed"/>.</summary>
    public void SetModes(string tenancyMode, string signInMode)
    {
        if (ModesAreFixed && (tenancyMode != TenancyMode || signInMode != SignInMode))
        {
            throw new InvalidOperationException("The modes of an application do not change after its first deployment.");
        }

        TenancyMode = tenancyMode;
        SignInMode = signInMode;
    }

    /// <summary>Keeps the ids of the client that was made at the identity provider.</summary>
    public void SetSignInClient(string projectId, string clientId)
    {
        SignInProjectId = projectId;
        SignInClientId = clientId;
    }

    /// <summary>The client at the identity provider is gone (or never existed): nothing is left to delete.</summary>
    public void MarkSignInClientDeleted(DateTimeOffset now) => SignInClientDeletedAt = now;

    /// <summary>Sets the egress mode. The caller has checked the value. A change waits for the next deployment, as a changed setting does.</summary>
    /// <returns>Whether the mode changed.</returns>
    public bool SetEgress(string mode, DateTimeOffset now)
    {
        if (mode == Egress)
        {
            return false;
        }

        Egress = mode;
        MarkSettingsChanged(now);
        return true;
    }

    /// <summary>What the operator reported (T10, T12). A report that is not newer than the last one changes nothing.</summary>
    /// <returns>Whether it was taken.</returns>
    public bool Observe(string state, long? databaseBytes, long? keyRingBytes, DateTimeOffset reportedAt, DateTimeOffset now)
    {
        if (ObservedAt is { } last && reportedAt <= last)
        {
            return false;
        }

        ObservedState = state;
        ObservedAt = reportedAt;
        DatabaseBytes = databaseBytes;
        KeyRingBytes = keyRingBytes;
        UpdatedAt = now;
        return true;
    }

    /// <summary>People want it to run or to stand still (A3, A4).</summary>
    public void Want(string state, DateTimeOffset now)
    {
        WantedState = state;
        UpdatedAt = now;
    }

    /// <summary>The removal finished (A5): the short name is free again.</summary>
    public void MarkRemoved(DateTimeOffset now)
    {
        RemovedAt = now;

        // The operator reports only what is on the server, and nothing of a removed application is: without this the record kept the last state it had (Running) for good.
        ObservedState = ObservedStates.None;
        ObservedAt = now;
        UpdatedAt = now;
    }

    /// <summary>A deployment succeeded (C5).</summary>
    /// <param name="releaseId">What runs now.</param>
    /// <param name="valuesReadAt">When the settings and secrets it runs with were read.</param>
    /// <param name="now">The time.</param>
    public void MarkDeployed(Guid releaseId, DateTimeOffset valuesReadAt, DateTimeOffset now)
    {
        CurrentReleaseId = releaseId;
        SettingsDeployedAt = valuesReadAt;
        UpdatedAt = now;
    }

    /// <summary>Its settings and secrets are being read for a deployment. Writing the row makes that and a change of a value exclude each other, so no change is taken for deployed that was not.</summary>
    public void MarkValuesRead(DateTimeOffset now) => UpdatedAt = now;

    /// <summary>A setting or secret was set, changed or cleared.</summary>
    public void MarkSettingsChanged(DateTimeOffset now)
    {
        SettingsChangedAt = now;
        UpdatedAt = now;
    }
}

/// <summary>How the application separates its tenants (A2).</summary>
public static class TenancyModes
{
    /// <summary>One organisation.</summary>
    public const string OneOrganisation = "Single";

    /// <summary>Many tenants.</summary>
    public const string ManyTenants = "Multi";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [OneOrganisation, ManyTenants];
}

/// <summary>How people sign in to the application (A2).</summary>
public static class SignInModes
{
    /// <summary>At an identity provider.</summary>
    public const string Oidc = "Oidc";

    /// <summary>With the application's own accounts and tokens.</summary>
    public const string Own = "Own";

    /// <summary>At the installation's own identity provider, through a client that the Console makes for this application (plan HOSTING-APP-SIGN-IN-PLAN, AD2).</summary>
    public const string Hosted = "Hosted";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Oidc, Own, Hosted];
}

/// <summary>Whether an application may reach the internet (egress block plan).</summary>
public static class EgressModes
{
    /// <summary>No restriction.</summary>
    public const string Open = "open";

    /// <summary>No route out except through the proxy with the list of allowed hosts.</summary>
    public const string Closed = "closed";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Open, Closed];
}

/// <summary>What people want of an application (A3).</summary>
public static class WantedStates
{
    /// <summary>It runs.</summary>
    public const string Running = "Running";

    /// <summary>It is kept and does not run.</summary>
    public const string Stopped = "Stopped";

    /// <summary>It is gone; final.</summary>
    public const string Removed = "Removed";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Running, Stopped, Removed];
}

/// <summary>What the operator reported (A3).</summary>
public static class ObservedStates
{
    /// <summary>Nothing of it is on the server.</summary>
    public const string None = "None";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [None, "Starting", "Running", "Unhealthy", "Stopped", "Unknown"];
}
