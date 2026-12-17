using System;
using System.Threading.Tasks;
using EolentHosting.Operator.Databases;
using Npgsql;

namespace EolentHosting.Applications.Tests;

/// <summary>The operator's work on the shared PostgreSQL (PRD, A5, A8, T15) against a real server.</summary>
[Collection("postgresql")]
public sealed class DatabasesTests(PostgreSql postgres)
{
    private const string Password = "p4ss'word with \"quotes\" and more";

    private readonly PostgreSqlDatabases _databases = new(postgres.AdministratorConnection);

    private static string Unique() => "t" + Guid.NewGuid().ToString("N")[..12];

    private string As(string slug, string password, string? database = null)
    {
        var login = "app_" + slug;
        return new NpgsqlConnectionStringBuilder(postgres.AdministratorConnection) { Username = login, Password = password, Database = database ?? login, Pooling = false }.ConnectionString;
    }

    private async Task<long> CountAsync(string sql, string slug)
    {
        await using var connection = new NpgsqlConnection(postgres.AdministratorConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        _ = command.Parameters.AddWithValue("n", "app_" + slug);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        _ = await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A5_the_database_and_the_login_are_made_once_and_a_second_run_changes_nothing()
    {
        var slug = Unique();
        await _databases.EnsureAsync(slug, Password, default);
        var first = (await CountAsync("SELECT oid::bigint FROM pg_roles WHERE rolname = @n", slug), await CountAsync("SELECT oid::bigint FROM pg_database WHERE datname = @n", slug));
        await _databases.EnsureAsync(slug, Password, default);
        var second = (await CountAsync("SELECT oid::bigint FROM pg_roles WHERE rolname = @n", slug), await CountAsync("SELECT oid::bigint FROM pg_database WHERE datname = @n", slug));
        Assert.Equal(first, second);
        await ExecAsync(As(slug, Password), "CREATE TABLE t (id int)");
    }

    [Fact]
    public async Task A5_a_login_reaches_only_its_own_database()
    {
        var one = Unique();
        var other = Unique();
        await _databases.EnsureAsync(one, Password, default);
        await _databases.EnsureAsync(other, Password, default);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(As(one, Password, "app_" + other), "SELECT 1"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);

        // The default databases (postgres, template1) let every login connect; closing them is a step of the server scripts (B7c), as it changes the server and not one application.
    }

    [Fact]
    public async Task A5_a_password_with_a_backslash_is_refused()
        => _ = await Assert.ThrowsAsync<ArgumentException>(() => _databases.EnsureAsync("a_slash", "back\\slash", default));

    [Fact]
    public async Task A5_a_new_password_replaces_the_old_one()
    {
        var slug = Unique();
        await _databases.EnsureAsync(slug, Password, default);
        await _databases.EnsureAsync(slug, "another-password", default);
        _ = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(As(slug, Password), "SELECT 1"));
        await ExecAsync(As(slug, "another-password"), "SELECT 1");
    }

    [Fact]
    public async Task A8_a_database_above_its_limit_refuses_writes_and_takes_them_again()
    {
        var slug = Unique();
        await _databases.EnsureAsync(slug, Password, default);
        var connection = As(slug, Password);
        await ExecAsync(connection, "CREATE TABLE t (id int)");

        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync();

        Assert.True(await _databases.SetReadOnlyAsync(slug, true, default));
        Assert.False(await _databases.SetReadOnlyAsync(slug, true, default));

        // The session that was open is ended, so that the state holds at once.
        _ = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var command = new NpgsqlCommand("INSERT INTO t VALUES (1)", open);
            _ = await command.ExecuteNonQueryAsync();
        });
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(connection, "INSERT INTO t VALUES (1)"));
        Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, refused.SqlState);
        await ExecAsync(connection, "SELECT * FROM t");

        Assert.True(await _databases.SetReadOnlyAsync(slug, false, default));
        Assert.False(await _databases.SetReadOnlyAsync(slug, false, default));
        await ExecAsync(connection, "INSERT INTO t VALUES (1)");
    }

    [Fact]
    public async Task A8_the_size_of_a_database_is_measured_and_a_missing_one_has_none()
    {
        var slug = Unique();
        Assert.Null(await _databases.SizeAsync(slug, default));
        Assert.False(await _databases.SetReadOnlyAsync(slug, true, default));
        await _databases.EnsureAsync(slug, Password, default);
        Assert.True(await _databases.SizeAsync(slug, default) > 1_000_000);
    }

    [Fact]
    public async Task A5_a_removed_application_leaves_neither_database_nor_login_and_removing_twice_is_fine()
    {
        var slug = Unique();
        await _databases.EnsureAsync(slug, Password, default);
        await using var open = new NpgsqlConnection(As(slug, Password));
        await open.OpenAsync();

        await _databases.DropAsync(slug, default);
        await _databases.DropAsync(slug, default);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pg_roles WHERE rolname = @n", slug));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pg_database WHERE datname = @n", slug));
    }

    [Fact]
    public async Task D5_the_history_of_migrations_is_read_and_a_database_without_it_has_none()
    {
        var slug = Unique();
        await _databases.EnsureAsync(slug, Password, default);
        Assert.Equal(new MigrationState(null, 0), await _databases.MigrationsAsync(slug, default));

        await ExecAsync(As(slug, Password), "CREATE TABLE public.__eolent_migrations (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL); INSERT INTO public.__eolent_migrations VALUES ('20261001_A', '10'), ('20261101_B', '10')");
        Assert.Equal(new MigrationState("20261101_B", 2), await _databases.MigrationsAsync(slug, default));
    }

    [Theory]
    [InlineData("")]
    [InlineData("with\0nul")]
    public async Task A5_a_password_that_a_literal_cannot_hold_is_refused(string password)
        => _ = await Assert.ThrowsAsync<ArgumentException>(() => _databases.EnsureAsync(Unique(), password, default));

    [Fact]
    public async Task A5_a_name_that_is_not_a_short_name_is_refused_before_anything_is_sent()
        => _ = await Assert.ThrowsAsync<ArgumentException>(() => _databases.DropAsync("x\"; DROP DATABASE postgres; --", default));
}
