using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Databases;

/// <summary>What the history of migrations of an application's database says (the trial): the latest id and how many rows there are.</summary>
/// <param name="Latest">The latest migration id; null when there is none or no table yet.</param>
/// <param name="Count">The number of migrations applied.</param>
public sealed record MigrationState(string? Latest, long Count);

/// <summary>The shared PostgreSQL as the operator uses it (PRD, A5, A8): one database and one login per application, named after it.</summary>
public interface IDatabases
{
    /// <summary>Makes the login and the database of an application when they are not there, and sets the password. Running it again changes nothing.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="password">The password of the login.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task EnsureAsync(string application, string password, CancellationToken cancellationToken);

    /// <summary>The size of the database in bytes; <see langword="null"/> when there is none.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<long?> SizeAsync(string application, CancellationToken cancellationToken);

    /// <summary>Makes the database read-only or writable again. It does something only when the state differs, and then ends the open sessions so that the new state holds at once.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="readOnly">The wanted state.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>Whether the state was changed.</returns>
    Task<bool> SetReadOnlyAsync(string application, bool readOnly, CancellationToken cancellationToken);

    /// <summary>Reads the history of migrations of the application's database. A database with no history table yet has none.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<MigrationState> MigrationsAsync(string application, CancellationToken cancellationToken);

    /// <summary>Drops the database and the login. Nothing is wrong with there being none.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task DropAsync(string application, CancellationToken cancellationToken);
}

/// <summary>Used where there is no PostgreSQL to manage: it measures nothing and changes nothing.</summary>
public sealed class NoDatabases : IDatabases
{
    /// <inheritdoc/>
    public Task EnsureAsync(string application, string password, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task<long?> SizeAsync(string application, CancellationToken cancellationToken) => Task.FromResult<long?>(null);

    /// <inheritdoc/>
    public Task<bool> SetReadOnlyAsync(string application, bool readOnly, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <inheritdoc/>
    public Task<MigrationState> MigrationsAsync(string application, CancellationToken cancellationToken) => Task.FromResult(new MigrationState(null, 0));

    /// <inheritdoc/>
    public Task DropAsync(string application, CancellationToken cancellationToken) => Task.CompletedTask;
}
