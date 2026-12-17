using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Operator.Rendering;
using Npgsql;

namespace EolentHosting.Operator.Databases;

/// <summary>
/// <see cref="IDatabases"/> over an administrator connection to the shared PostgreSQL. Names come from <see cref="Names.DatabaseOf"/> and are checked against their own pattern before they are written as identifiers;
/// the password is written as a literal with its quotes doubled, because a role statement takes no parameters.
/// </summary>
public sealed partial class PostgreSqlDatabases(string administratorConnection) : IDatabases
{
    /// <inheritdoc/>
    public async Task EnsureAsync(string application, string password, CancellationToken cancellationToken)
    {
        var name = Identifier(application);
        var literal = Literal(password);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        if (!await ExistsAsync(connection, "SELECT 1 FROM pg_roles WHERE rolname = @n", name, cancellationToken).ConfigureAwait(false))
        {
            await RunAsync(connection, $"CREATE ROLE \"{name}\" LOGIN PASSWORD {literal} NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION CONNECTION LIMIT 50", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RunAsync(connection, $"ALTER ROLE \"{name}\" LOGIN PASSWORD {literal} NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION", cancellationToken).ConfigureAwait(false);
        }

        if (!await ExistsAsync(connection, "SELECT 1 FROM pg_database WHERE datname = @n", name, cancellationToken).ConfigureAwait(false))
        {
            await RunAsync(connection, $"CREATE DATABASE \"{name}\" OWNER \"{name}\"", cancellationToken).ConfigureAwait(false);
        }

        // Nobody else may connect: the shared PostgreSQL holds the databases of all applications.
        await RunAsync(connection, $"REVOKE CONNECT ON DATABASE \"{name}\" FROM PUBLIC", cancellationToken).ConfigureAwait(false);
        await RunAsync(connection, $"GRANT CONNECT ON DATABASE \"{name}\" TO \"{name}\"", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<long?> SizeAsync(string application, CancellationToken cancellationToken)
    {
        var name = Identifier(application);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SELECT pg_database_size(datname) FROM pg_database WHERE datname = @n", connection);
        _ = command.Parameters.AddWithValue("n", name);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long size ? size : null;
    }

    /// <inheritdoc/>
    public async Task<bool> SetReadOnlyAsync(string application, bool readOnly, CancellationToken cancellationToken)
    {
        var name = Identifier(application);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await ExistsAsync(connection, "SELECT 1 FROM pg_database WHERE datname = @n", name, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await using var read = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_db_role_setting s JOIN pg_database d ON d.oid = s.setdatabase WHERE d.datname = @n AND s.setrole = 0 AND 'default_transaction_read_only=on' = ANY (s.setconfig))",
            connection);
        _ = read.Parameters.AddWithValue("n", name);
        var current = await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
        if (current == readOnly)
        {
            return false;
        }

        await RunAsync(connection, readOnly ? $"ALTER DATABASE \"{name}\" SET default_transaction_read_only = on" : $"ALTER DATABASE \"{name}\" RESET default_transaction_read_only", cancellationToken).ConfigureAwait(false);
        await EndSessionsAsync(connection, name, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task<MigrationState> MigrationsAsync(string application, CancellationToken cancellationToken)
    {
        var name = Identifier(application);
        var builder = new NpgsqlConnectionStringBuilder(administratorConnection) { Database = name, Pooling = false };
        try
        {
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT max(\"MigrationId\"), count(*) FROM public.__eolent_migrations", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            _ = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return new MigrationState(await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(0), reader.GetInt64(1));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return new MigrationState(null, 0);
        }
    }

    /// <inheritdoc/>
    public async Task DropAsync(string application, CancellationToken cancellationToken)
    {
        var name = Identifier(application);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await RunAsync(connection, $"ALTER DATABASE \"{name}\" ALLOW_CONNECTIONS false", cancellationToken, ignoreMissing: true).ConfigureAwait(false);
        await EndSessionsAsync(connection, name, cancellationToken).ConfigureAwait(false);
        await RunAsync(connection, $"DROP DATABASE IF EXISTS \"{name}\"", cancellationToken).ConfigureAwait(false);
        await RunAsync(connection, $"DROP ROLE IF EXISTS \"{name}\"", cancellationToken).ConfigureAwait(false);
    }

    private static string Identifier(string application)
    {
        var name = Names.DatabaseOf(application);
        return NamePattern().IsMatch(name) ? name : throw new ArgumentException("The short name does not make a database name.", nameof(application));
    }

    private static string Literal(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Contains('\0', StringComparison.Ordinal) || password.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("The password is empty or has a character that a literal cannot hold (a zero byte or a backslash, which a server with standard_conforming_strings off would read as an escape).", nameof(password));
        }

        return "'" + password.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(administratorConnection);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql, string name, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        _ = command.Parameters.AddWithValue("n", name);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task EndSessionsAsync(NpgsqlConnection connection, string name, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @n AND pid <> pg_backend_pid()", connection);
        _ = command.Parameters.AddWithValue("n", name);
        _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken, bool ignoreMissing = false)
    {
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (ignoreMissing && exception.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
        }
    }

    [GeneratedRegex(@"^app_[a-z0-9_]{1,60}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamePattern();
}
