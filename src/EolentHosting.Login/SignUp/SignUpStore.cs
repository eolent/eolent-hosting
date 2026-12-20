using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
}

/// <summary>The append-only records of what the gate did.</summary>
public interface IComplianceLog
{
    /// <summary>Adds an entry.</summary>
    Task AppendAsync(string kind, string? userId, object details, CancellationToken cancellationToken);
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
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(context.SignUps.Where(r => r.UserId == userId), cancellationToken);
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

    public Task AppendAsync(string kind, string? userId, object details, CancellationToken cancellationToken)
    {
        _log.Enqueue(new ComplianceRecord { Id = Guid.NewGuid(), At = time.GetUtcNow(), UserId = userId, Kind = kind, Json = JsonSerializer.Serialize(details) });
        return Task.CompletedTask;
    }
}
