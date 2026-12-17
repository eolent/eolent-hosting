using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>One named value an application gets when it starts (C1). Not secret: it is shown to the people who may manage settings, and the audit log has it.</summary>
public sealed class ApplicationSetting : ITenantScoped, IVersioned
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The name, as the Eolent deployment kit or the application's configuration uses it.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The value.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One secret of an application (C1, C3). Its value is written and never read back by a person.</summary>
public sealed class ApplicationSecret : ITenantScoped, IVersioned
{
    /// <summary>The identifier; part of the purpose the value is protected under.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The protected text, never the plain value. The name ends in Secret, so the platform treats it as sensitive.</summary>
    public string ValueSecret { get; set; } = string.Empty;

    /// <summary>True for a value the system made (C3); people cannot change it.</summary>
    public bool Generated { get; init; }

    /// <summary>When it was set: shown instead of the value.</summary>
    public DateTimeOffset SetAt { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An own domain of an application (N2, N3). Not called <c>Domain</c>, because that is the name of a layer of every module.</summary>
public sealed class ApplicationDomain : ITenantScoped, IVersioned
{
    /// <summary>How long a new domain is checked by itself (N3).</summary>
    public static readonly TimeSpan CheckPeriod = TimeSpan.FromDays(7);

    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The host name in lower case and ASCII form.</summary>
    public string HostName { get; init; } = string.Empty;

    /// <summary>One of <see cref="DomainStates"/>.</summary>
    public string State { get; private set; } = DomainStates.Pending;

    /// <summary>True for the primary one, null for the others (N5).</summary>
    public bool? IsPrimary { get; private set; }

    /// <summary>When the operator last looked.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>What it found instead.</summary>
    public string? CheckNote { get; private set; }

    /// <summary>While pending: when the checks stop by themselves.</summary>
    public DateTimeOffset? ChecksEndAt { get; init; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>When it last changed.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The operator saw that the host leads to this server (N3): it is routed from now on.</summary>
    /// <param name="now">The time.</param>
    /// <returns>Whether the state changed.</returns>
    public bool Seen(DateTimeOffset now)
    {
        CheckedAt = now;
        CheckNote = null;
        UpdatedAt = now;
        if (State == DomainStates.Active)
        {
            return false;
        }

        State = DomainStates.Active;
        return true;
    }

    /// <summary>The operator looked and the host does not lead here.</summary>
    /// <param name="now">The time.</param>
    /// <param name="note">What it found instead.</param>
    public void NotSeen(DateTimeOffset now, string? note)
    {
        CheckedAt = now;
        CheckNote = note is { Length: > 300 } ? note[..300] : note;
        UpdatedAt = now;
    }
}

/// <summary>The states of an own domain (PRD, section 5).</summary>
public static class DomainStates
{
    /// <summary>Not yet seen to lead to this server; not routed.</summary>
    public const string Pending = "Pending";

    /// <summary>Routed.</summary>
    public const string Active = "Active";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Pending, Active];
}
