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

/// <summary>The row of a server's report.</summary>
public interface IServerReportStore
{
    /// <summary>The tracked row of a server in the current tenant, or null.</summary>
    Task<ServerReport?> FindAsync(string server, CancellationToken cancellationToken);

    /// <summary>The rows of the current tenant, not tracked.</summary>
    Task<IReadOnlyList<ServerReport>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row.</summary>
    void Add(ServerReport report);
}

/// <summary>What the operator reports every 15 seconds (T10, T12): the observed state is changed by nothing else.</summary>
public sealed class OperatorReportService(IHostedApplicationStore applications, IServerReportStore reports, IUnitOfWork unit, IIdGenerator ids, TimeProvider time)
{
    /// <summary>How far ahead of this clock the operator's time may be: a report from the future would be kept and every later one ignored (T12).</summary>
    public static readonly TimeSpan ClockMargin = TimeSpan.FromMinutes(5);

    /// <summary>The most applications in one report.</summary>
    public const int MaxApplications = 1000;

    /// <summary>Refuses a report that is not well formed (T12), before anything is looked up.</summary>
    /// <param name="request">The report.</param>
    /// <param name="now">This clock's time.</param>
    /// <exception cref="EolentValidationException">The first problems.</exception>
    public static void Validate(ServerReportRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<ValidationItem>();
        if (string.IsNullOrEmpty(request.Server))
        {
            items.Add(ValidationItem.Required("/server"));
        }
        else if (request.Server.Length > 50)
        {
            items.Add(ValidationItem.Invalid("/server"));
        }

        if (request.ReportedAt is null)
        {
            items.Add(ValidationItem.Required("/reportedAt"));
        }
        else if (request.ReportedAt > now + ClockMargin)
        {
            items.Add(ValidationItem.Invalid("/reportedAt"));
        }

        if (request.MemoryTotalBytes is not >= 0)
        {
            items.Add(ValidationItem.Invalid("/memoryTotalBytes"));
        }

        if (request.MemoryFreeBytes is not >= 0 || request.MemoryFreeBytes > request.MemoryTotalBytes)
        {
            items.Add(ValidationItem.Invalid("/memoryFreeBytes"));
        }

        if (request.LimitsMegabytes is not >= 0)
        {
            items.Add(ValidationItem.Invalid("/limitsMegabytes"));
        }

        var reported = request.Applications ?? [];
        if (reported.Count > MaxApplications)
        {
            items.Add(ValidationItem.Invalid("/applications"));
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < reported.Count; i++)
            {
                var one = reported[i];
                if (one is null || !ShortNames.IsValid(one.Application) || !seen.Add(one.Application!))
                {
                    items.Add(ValidationItem.Invalid($"/applications/{i}/application"));
                }
                else if (one.State is null || !ObservedStates.All.Contains(one.State))
                {
                    items.Add(ValidationItem.Invalid($"/applications/{i}/state"));
                }
                else if (one.DatabaseBytes is < 0)
                {
                    items.Add(ValidationItem.Invalid($"/applications/{i}/databaseBytes"));
                }
                else if (one.KeyRingBytes is < 0)
                {
                    items.Add(ValidationItem.Invalid($"/applications/{i}/keyRingBytes"));
                }
            }
        }

        if (items.Count > 0)
        {
            throw new EolentValidationException(items.Take(20).ToList());
        }
    }

    /// <summary>Takes the report into the current tenant: the applications of it that are here, and the server. It answers which of these have a database over its limit, and which are at 80% (A8).</summary>
    public async Task<(IReadOnlyList<string> ReadOnly, IReadOnlyList<string> Warning)> ApplyAsync(ServerReportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reported = (request.Applications ?? []).ToDictionary(static a => a.Application!, StringComparer.Ordinal);
        var now = time.GetUtcNow();
        var at = request.ReportedAt!.Value;
        var changed = false;
        List<string> readOnly = [], warning = [];
        foreach (var application in await applications.BySlugsAsync(reported.Keys, cancellationToken).ConfigureAwait(false))
        {
            var one = reported[application.Slug];
            changed |= application.Observe(one.State!, one.DatabaseBytes, one.KeyRingBytes, at, now);

            // What the Console knows now, not only what this report said: an older report has not changed the size.
            var limit = application.DatabaseMegabytes * 1024L * 1024;
            if (application.DatabaseBytes is { } size && size > limit)
            {
                readOnly.Add(application.Slug);
            }
            else if (application.DatabaseBytes is { } near && near * 5 >= limit * 4)
            {
                warning.Add(application.Slug);
            }
        }

        var row = await reports.FindAsync(request.Server!, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new ServerReport { Id = ids.NewId(), Server = request.Server! };
            reports.Add(row);
        }

        changed |= row.Take(at, request.MemoryTotalBytes!.Value, request.MemoryFreeBytes!.Value, request.LimitsMegabytes!.Value, now);
        if (changed)
        {
            await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return (readOnly, warning);
    }
}
