using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.SignUp;

/// <summary>The facts kept for one account (the identity provider's user): what the person told us and what we saw at sign-up. Kept in the page's own database. It holds personal data (name, address, IP address); it is never written to a log or a counter.</summary>
public sealed class SignUpRecord
{
    /// <summary>The identity provider's user id.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The verified e-mail address the person signed up with.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>The person's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The organisation, or null for an individual.</summary>
    public string? Organisation { get; set; }

    /// <summary>The country of the organisation (ISO 3166-1 alpha-2).</summary>
    public string Country { get; set; } = string.Empty;

    /// <summary>The region, asked for Ukraine only.</summary>
    public string? Region { get; set; }

    /// <summary>The IP address the sign-up came from.</summary>
    public string SignUpIp { get; set; } = string.Empty;

    /// <summary>The country of that address, when the list knows it.</summary>
    public string? IpCountry { get; set; }

    /// <summary>When the account was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The version of the terms the person accepted last.</summary>
    public string? TermsVersion { get; set; }

    /// <summary>When the terms were accepted.</summary>
    public DateTimeOffset? TermsAcceptedAt { get; set; }

    /// <summary>The version of the two statements (wording and list) the person confirmed last.</summary>
    public string? StatementsVersion { get; set; }

    /// <summary>When the statements were confirmed.</summary>
    public DateTimeOffset? StatementsAcceptedAt { get; set; }

    /// <summary>Whether the account is held: <see cref="HoldKind.None"/>, only new deployments blocked, or fully held (no sign-in, applications stopped).</summary>
    public HoldKind Hold { get; set; }

    /// <summary>Why it is held (a fixed name such as <c>blocked_country</c>).</summary>
    public string? HoldReason { get; set; }

    /// <summary>When the hold began.</summary>
    public DateTimeOffset? HoldAt { get; set; }
}

/// <summary>How far an account is held. Only a person (David) lifts a hold.</summary>
public enum HoldKind
{
    /// <summary>Not held.</summary>
    None,

    /// <summary>New deployments are blocked; running applications go on until the case is decided.</summary>
    NewDeployments,

    /// <summary>Fully held: no sign-in, and the applications are stopped.</summary>
    Full,
}

/// <summary>An entry of the append-only records (S6): what was checked, held, decided or refused. Entries are never changed or deleted by the page (the database refuses it); the data is JSON.</summary>
public sealed class ComplianceRecord
{
    /// <summary>The id.</summary>
    public Guid Id { get; set; }

    /// <summary>When it happened.</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>The account it is about (the identity provider's user id); null for a refused attempt that made none.</summary>
    public string? UserId { get; set; }

    /// <summary>The kind, a fixed name such as <c>signup</c> or <c>refused</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The details, as JSON.</summary>
    public string Json { get; set; } = "{}";
}

/// <summary>Where the facts of an account are kept.</summary>
public interface ISignUpStore
{
    /// <summary>Keeps the facts of a new account.</summary>
    Task SaveAsync(SignUpRecord record, CancellationToken cancellationToken);

    /// <summary>The facts of an account, or null when none are kept.</summary>
    Task<SignUpRecord?> FindAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Notes that the terms and/or the statements were accepted (null: unchanged); false when no facts are kept for the account.</summary>
    Task<bool> SetAcceptanceAsync(string userId, string? termsVersion, string? statementsVersion, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Every account's facts (for the rechecks).</summary>
    Task<IReadOnlyList<SignUpRecord>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Holds an account (or changes how far); false when no facts are kept for it.</summary>
    Task<bool> SetHoldAsync(string userId, HoldKind hold, string? reason, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>The append-only records of what the gate did.</summary>
public interface IComplianceLog
{
    /// <summary>Adds an entry.</summary>
    Task AppendAsync(string kind, string? userId, object details, CancellationToken cancellationToken);

    /// <summary>The newest entry of a kind, or null.</summary>
    Task<ComplianceRecord?> LatestAsync(string kind, CancellationToken cancellationToken);

    /// <summary>Every entry about an account, oldest first; with a null <paramref name="userId"/>, the entries about nobody (the refused attempts and the list changes).</summary>
    Task<IReadOnlyList<ComplianceRecord>> ForAsync(string? userId, CancellationToken cancellationToken);
}

/// <summary>Keeps the facts and the records in the database of the page.</summary>
internal sealed class EfSignUpStore(IServiceScopeFactory scopes, TimeProvider time) : ISignUpStore, IComplianceLog
{
    public async Task SaveAsync(SignUpRecord record, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        context.SignUps.Add(record);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<SignUpRecord?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        return await context.SignUps.Where(r => r.UserId == userId).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SignUpRecord>> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(context.SignUps.OrderBy(r => r.CreatedAt), cancellationToken);
    }

    public async Task<bool> SetAcceptanceAsync(string userId, string? termsVersion, string? statementsVersion, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        var record = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(context.SignUps.Where(r => r.UserId == userId), cancellationToken);
        if (record is null)
        {
            return false;
        }

        Accept(record, termsVersion, statementsVersion, at);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    internal static void Accept(SignUpRecord record, string? termsVersion, string? statementsVersion, DateTimeOffset at)
    {
        if (termsVersion is not null)
        {
            record.TermsVersion = termsVersion;
            record.TermsAcceptedAt = at;
        }

        if (statementsVersion is not null)
        {
            record.StatementsVersion = statementsVersion;
            record.StatementsAcceptedAt = at;
        }
    }

    public async Task<bool> SetHoldAsync(string userId, HoldKind hold, string? reason, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        var record = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(context.SignUps.Where(r => r.UserId == userId), cancellationToken);
        if (record is null)
        {
            return false;
        }

        record.Hold = hold;
        record.HoldReason = hold == HoldKind.None ? null : reason;
        record.HoldAt = hold == HoldKind.None ? null : at;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<ComplianceRecord?> LatestAsync(string kind, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(context.Records.Where(r => r.Kind == kind).OrderByDescending(r => r.At), cancellationToken);
    }

    public async Task<IReadOnlyList<ComplianceRecord>> ForAsync(string? userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(context.Records.Where(r => r.UserId == userId).OrderBy(r => r.At), cancellationToken);
    }

    public async Task AppendAsync(string kind, string? userId, object details, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        context.Records.Add(new ComplianceRecord { Id = Guid.NewGuid(), At = time.GetUtcNow(), UserId = userId, Kind = kind, Json = JsonSerializer.Serialize(details) });
        await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>A store in memory: for the tests and for a page started without a database.</summary>
internal sealed class InMemorySignUpStore(TimeProvider time) : ISignUpStore, IComplianceLog
{
    private readonly ConcurrentDictionary<string, SignUpRecord> _records = new();
    private readonly ConcurrentQueue<ComplianceRecord> _log = new();

    public IReadOnlyList<ComplianceRecord> Log => [.. _log];

    public IEnumerable<SignUpRecord> Records => _records.Values;

    public Task SaveAsync(SignUpRecord record, CancellationToken cancellationToken)
    {
        _records[record.UserId] = record;
        return Task.CompletedTask;
    }

    public Task<SignUpRecord?> FindAsync(string userId, CancellationToken cancellationToken) => Task.FromResult(_records.GetValueOrDefault(userId));

    public Task<IReadOnlyList<SignUpRecord>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SignUpRecord>>([.. _records.Values]);

    public Task<bool> SetAcceptanceAsync(string userId, string? termsVersion, string? statementsVersion, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (!_records.TryGetValue(userId, out var record))
        {
            return Task.FromResult(false);
        }

        EfSignUpStore.Accept(record, termsVersion, statementsVersion, at);
        return Task.FromResult(true);
    }

    public Task<bool> SetHoldAsync(string userId, HoldKind hold, string? reason, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (!_records.TryGetValue(userId, out var record))
        {
            return Task.FromResult(false);
        }

        record.Hold = hold;
        record.HoldReason = hold == HoldKind.None ? null : reason;
        record.HoldAt = hold == HoldKind.None ? null : at;
        return Task.FromResult(true);
    }

    public Task<ComplianceRecord?> LatestAsync(string kind, CancellationToken cancellationToken) => Task.FromResult(_log.LastOrDefault(r => r.Kind == kind));

    public Task<IReadOnlyList<ComplianceRecord>> ForAsync(string? userId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ComplianceRecord>>([.. _log.Where(r => r.UserId == userId).OrderBy(r => r.At)]);

    public Task AppendAsync(string kind, string? userId, object details, CancellationToken cancellationToken)
    {
        _log.Enqueue(new ComplianceRecord { Id = Guid.NewGuid(), At = time.GetUtcNow(), UserId = userId, Kind = kind, Json = JsonSerializer.Serialize(details) });
        return Task.CompletedTask;
    }
}
