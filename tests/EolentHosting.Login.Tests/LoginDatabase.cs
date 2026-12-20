using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Eolent.Kernel.Testing.Data.PostgreSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.Tests;

/// <summary>One real PostgreSQL server for the tests that need the page's database (Docker).</summary>
public sealed class LoginPostgres : IAsyncLifetime
{
    private readonly PostgreSqlTestServer _server = Environment.GetEnvironmentVariable("EOLENT_TEST_POSTGRES_IMAGE") is { Length: > 0 } image ? new(image) : new();

    public async Task InitializeAsync() => await _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    /// <summary>A page's services on a new, migrated database of its own.</summary>
    public async Task<ServiceProvider> MigratedAsync(string name)
    {
        var connection = _server.EmptyDatabase(name);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["APP_CONNECTION"] = connection,
            ["Eolent:Tenancy:Mode"] = "Single",
            ["Eolent:Tenancy:BuiltInTenantId"] = "0f9d3f0e-6a52-4c8a-9d63-1a2b3c4d5e6f",
            ["Login:PublicUrl"] = "https://login.example.test",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(static b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLoginPage(configuration);
        services.AddLoginPlatform(configuration);
        var provider = services.BuildServiceProvider();
        await EolentDatabase.MigrateAsync<LoginContext>(provider);
        return provider;
    }
}

[CollectionDefinition("login-postgres")]
public sealed class LoginPostgresFixtureDefinition : ICollectionFixture<LoginPostgres>;
