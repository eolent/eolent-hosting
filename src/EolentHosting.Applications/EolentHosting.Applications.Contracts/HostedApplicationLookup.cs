using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Applications.Contracts;

/// <summary>What another module learns about an application.</summary>
/// <param name="Id">The identifier.</param>
/// <param name="Name">The display name.</param>
/// <param name="Slug">The short name, after which the database and the volumes are named.</param>
public sealed record HostedApplicationInfo(Guid Id, string Name, string Slug);

/// <summary>
/// The lookups other modules use instead of reading this module's tables (ADR 0009, rule 2): get by id, get many by ids, search. A module that stores an id of this module declares it under
/// <c>dependencies</c> in its manifest. The lookup returns only what the current tenant owns.
/// </summary>
public interface IHostedApplicationLookup
{
    /// <summary>The most ids <see cref="GetManyAsync"/> accepts and the most items <see cref="SearchAsync"/> returns: a larger request is refused, so no caller hands the database an unbounded query.</summary>
    public const int MaxItems = 200;

    /// <summary>One row by id, or null when the current tenant has none.</summary>
    Task<HostedApplicationInfo?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The rows with these ids (at most <see cref="MaxItems"/> ids); an id the current tenant does not own is left out.</summary>
    Task<IReadOnlyList<HostedApplicationInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The rows whose name or short name contains the text (the case does not matter), at most <paramref name="limit"/> (1 to <see cref="MaxItems"/>).</summary>
    Task<IReadOnlyList<HostedApplicationInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken);
}
