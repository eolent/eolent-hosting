using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>Where a case stands. An undecided case stays open: it never turns into a refusal or a clearance by itself.</summary>
public enum CaseStatus
{
    /// <summary>Waiting for the person who decides.</summary>
    Open,

    /// <summary>Decided: not the listed party. The same account and the same list entry are not looked at again.</summary>
    Cleared,

    /// <summary>Decided: the listed party. The account stays held fully and the decision is recorded.</summary>
    Confirmed,
}

/// <summary>One possible match of one account's name with one list entry, and what was decided about it.</summary>
public sealed class ScreeningCase
{
    /// <summary>The case's id.</summary>
    public Guid Id { get; set; }

    /// <summary>The account.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary><c>person</c> or <c>organisation</c>: which of the two names matched.</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>The name of the account that matched.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The account's stated country.</summary>
    public string Country { get; set; } = string.Empty;

    /// <summary><c>signup</c> or <c>recheck</c>.</summary>
    public string Stage { get; set; } = string.Empty;

    /// <summary>The list (<c>Eu</c>, <c>Uk</c>, <c>Ofac</c>) and the entry's id in it.</summary>
    public string List { get; set; } = string.Empty;

    /// <summary>The entry's id in its list.</summary>
    public string EntryId { get; set; } = string.Empty;

    /// <summary>The listed name (or alias) that matched.</summary>
    public string MatchedName { get; set; } = string.Empty;

    /// <summary>The similarity, 0 to 1.</summary>
    public double Score { get; set; }

    /// <summary>The normalised names are identical.</summary>
    public bool Exact { get; set; }

    /// <summary>The entry lists the account's stated country. Shown and used to order the queue; it never clears a case.</summary>
    public bool SameCountry { get; set; }

    /// <summary>The countries the entry lists, for the person who decides.</summary>
    public string ListedCountries { get; set; } = string.Empty;

    /// <summary>The birth dates the entry lists.</summary>
    public string BirthDates { get; set; } = string.Empty;

    /// <summary>The version of the lists that produced the case.</summary>
    public string ListsVersion { get; set; } = string.Empty;

    /// <summary>The status.</summary>
    public CaseStatus Status { get; set; }

    /// <summary>When it was opened.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When it was decided.</summary>
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>Who decided.</summary>
    public string? DecidedBy { get; set; }

    /// <summary>The reason given.</summary>
    public string? Note { get; set; }
}

/// <summary>The cases of the screening.</summary>
public interface IScreeningCases
{
    /// <summary>Opens a case unless one exists for the same account and the same list entry (whatever its status): a decision is not reopened. Returns whether it was added.</summary>
    Task<bool> AddAsync(ScreeningCase screeningCase, CancellationToken cancellationToken);

    /// <summary>The case, or null.</summary>
    Task<ScreeningCase?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Every case of an account, or every case when <paramref name="userId"/> is null.</summary>
    Task<IReadOnlyList<ScreeningCase>> ListAsync(string? userId, CancellationToken cancellationToken);

    /// <summary>Whether the account has a case with that list entry (any status).</summary>
    Task<bool> ExistsAsync(string userId, string list, string entryId, CancellationToken cancellationToken);

    /// <summary>Records the decision; false when the case is not open.</summary>
    Task<bool> DecideAsync(Guid id, CaseStatus status, string by, string? note, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>The order of the queue: exact first, then the same country, then the highest score, then the oldest.</summary>
public static class CaseOrder
{
    /// <summary>Orders cases for the person who decides.</summary>
    public static IEnumerable<ScreeningCase> Queue(IEnumerable<ScreeningCase> cases)
        => cases.OrderByDescending(static c => c.Exact).ThenByDescending(static c => c.SameCountry).ThenByDescending(static c => c.Score).ThenBy(static c => c.CreatedAt);
}

internal sealed class InMemoryScreeningCases : IScreeningCases
{
    private readonly ConcurrentDictionary<Guid, ScreeningCase> _cases = new();
    private readonly Lock _gate = new();

    public Task<bool> AddAsync(ScreeningCase screeningCase, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_cases.Values.Any(c => c.UserId == screeningCase.UserId && c.List == screeningCase.List && c.EntryId == screeningCase.EntryId))
            {
                return Task.FromResult(false);
            }

            _cases[screeningCase.Id] = screeningCase;
            return Task.FromResult(true);
        }
    }

    public Task<ScreeningCase?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_cases.GetValueOrDefault(id));

    public Task<IReadOnlyList<ScreeningCase>> ListAsync(string? userId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ScreeningCase>>([.. _cases.Values.Where(c => userId is null || c.UserId == userId).OrderBy(static c => c.CreatedAt)]);

    public Task<bool> ExistsAsync(string userId, string list, string entryId, CancellationToken cancellationToken)
        => Task.FromResult(_cases.Values.Any(c => c.UserId == userId && c.List == list && c.EntryId == entryId));

    public Task<bool> DecideAsync(Guid id, CaseStatus status, string by, string? note, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_cases.TryGetValue(id, out var found) || found.Status != CaseStatus.Open)
            {
                return Task.FromResult(false);
            }

            (found.Status, found.DecidedBy, found.Note, found.DecidedAt) = (status, by, note, at);
            return Task.FromResult(true);
        }
    }
}

internal sealed class EfScreeningCases(IServiceScopeFactory scopes) : IScreeningCases
{
    public async Task<bool> AddAsync(ScreeningCase screeningCase, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        if (await context.Cases.AnyAsync(c => c.UserId == screeningCase.UserId && c.List == screeningCase.List && c.EntryId == screeningCase.EntryId, cancellationToken))
        {
            return false;
        }

        context.Cases.Add(screeningCase);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // The same case was added at the same time by another pass: the unique index keeps one. Any other failure goes up, and the account is held as unscreened.
            return false;
        }
    }

    public async Task<ScreeningCase?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LoginContext>().Cases.Where(c => c.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ScreeningCase>> ListAsync(string? userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<LoginContext>().Cases.AsQueryable();
        if (userId is not null)
        {
            query = query.Where(c => c.UserId == userId);
        }

        return await query.OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
    }

    public async Task<bool> ExistsAsync(string userId, string list, string entryId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LoginContext>().Cases.AnyAsync(c => c.UserId == userId && c.List == list && c.EntryId == entryId, cancellationToken);
    }

    public async Task<bool> DecideAsync(Guid id, CaseStatus status, string by, string? note, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        var found = await context.Cases.Where(c => c.Id == id).FirstOrDefaultAsync(cancellationToken);
        if (found is null || found.Status != CaseStatus.Open)
        {
            return false;
        }

        (found.Status, found.DecidedBy, found.Note, found.DecidedAt) = (status, by, note, at);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
