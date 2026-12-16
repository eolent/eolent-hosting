using System;
using System.Collections.Generic;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>One archive of source code, as it arrived and passed the checks (U1 to U5). It never changes; only its file is deleted one day.</summary>
public sealed class SourceUpload : ITenantScoped
{
    /// <summary>How many unused files are named.</summary>
    public const int MaxUnusedFiles = 50;

    /// <summary>The identifier, and the name of the file in the storage.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant; stamped by the data layer.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The application.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>SHA-256 of the archive, in lower-case hexadecimal digits.</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>The size of the archive.</summary>
    public long Bytes { get; init; }

    /// <summary>The Eolent version the source says it is for.</summary>
    public string EolentVersion { get; init; } = string.Empty;

    /// <summary>Whether it has a web project.</summary>
    public bool HasWeb { get; init; }

    /// <summary>The files that the system replaces by its own (U7).</summary>
    public IReadOnlyList<string> UnusedFiles { get; init; } = [];

    /// <summary>Who uploaded it.</summary>
    public string? RequestedBySubject { get; init; }

    /// <summary>When it arrived.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When its file was deleted; the row stays.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}
