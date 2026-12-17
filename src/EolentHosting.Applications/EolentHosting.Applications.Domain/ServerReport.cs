using System;
using Eolent.Kernel.Tenants;

namespace EolentHosting.Applications.Domain;

/// <summary>What the operator last said about a server (T12): its memory and the sum of the limits it has started. The state and the sizes of each application are on its own row.</summary>
public sealed class ServerReport : ITenantScoped
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The server; one row each.</summary>
    public string Server { get; init; } = string.Empty;

    /// <summary>The operator's own time in the report; an older report is ignored.</summary>
    public DateTimeOffset ReportedAt { get; private set; }

    /// <summary>The server's memory, in bytes.</summary>
    public long MemoryTotalBytes { get; private set; }

    /// <summary>The free part of it, in bytes.</summary>
    public long MemoryFreeBytes { get; private set; }

    /// <summary>The sum of the memory limits of what the operator has started (A6), in MB.</summary>
    public int LimitsMegabytes { get; private set; }

    /// <summary>When the row was written.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Takes a report when it is newer than the last one.</summary>
    /// <returns>Whether it was taken.</returns>
    public bool Take(DateTimeOffset reportedAt, long memoryTotalBytes, long memoryFreeBytes, int limitsMegabytes, DateTimeOffset now)
    {
        if (ReportedAt != default && reportedAt <= ReportedAt)
        {
            return false;
        }

        ReportedAt = reportedAt;
        MemoryTotalBytes = memoryTotalBytes;
        MemoryFreeBytes = memoryFreeBytes;
        LimitsMegabytes = limitsMegabytes;
        UpdatedAt = now;
        return true;
    }
}
