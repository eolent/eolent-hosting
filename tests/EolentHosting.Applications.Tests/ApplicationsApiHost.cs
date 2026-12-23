using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Audit.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Eolent.Kernel.Testing.Data.PostgreSql;
using EolentHosting.Applications.Api;
using EolentHosting.Applications.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Applications.Tests;

/// <summary>One PostgreSQL server (Docker, through Testcontainers) for all tests of the module; each host gets a database of its own.</summary>
public sealed class PostgreSql : IAsyncLifetime, IAsyncDisposable
{
    // CI sets EOLENT_TEST_POSTGRES_IMAGE to a mirror: the runners share addresses and Docker Hub refuses anonymous pulls from them when it is busy.
    private readonly PostgreSqlTestServer _server = Environment.GetEnvironmentVariable("EOLENT_TEST_POSTGRES_IMAGE") is { Length: > 0 } image ? new(image) : new();

    public Task InitializeAsync() => _server.StartAsync();

    public Task DisposeAsync() => _server.DisposeAsync().AsTask();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    /// <summary>An administrator connection to the server, for the tests of what the operator does to a shared PostgreSQL.</summary>
    public string AdministratorConnection => _server.ServerConnectionString;

    /// <summary>The module in a real pipeline on a new, empty database.</summary>
    /// <param name="network">Whether requests go over the network to the real web server, which has limits of its own, instead of staying in memory.</param>
    public ApplicationsApiHost Host(bool network = false) => new(_server.EmptyDatabase(Guid.NewGuid().ToString("N")), network);
}

/// <summary>The tests that share the server.</summary>
[CollectionDefinition("postgresql")]
public sealed class PostgreSqlTests : ICollectionFixture<PostgreSql>
{
}

/// <summary>
/// The Applications module in a real pipeline on PostgreSQL: tenancy, authentication with test tokens, permissions, problem details, ETags, idempotency, protected secrets, the audit log and the outbox.
/// Two tenants, an administrator in each (every permission) and users of tenant A with few or no grants. The schema comes from the model; the host's migrations are checked in CI.
/// </summary>
public sealed class ApplicationsApiHost : IAsyncDisposable
{
    /// <summary>The first tenant.</summary>
    public static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    /// <summary>The second tenant.</summary>
    public static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");

    /// <summary>The administrator of tenant A.</summary>
    public static readonly Guid AdminA = Guid.Parse("aaaaaaaa-0000-4000-8000-0000000000aa");

    /// <summary>The administrator of tenant B.</summary>
    public static readonly Guid AdminB = Guid.Parse("bbbbbbbb-0000-4000-8000-0000000000bb");

    /// <summary>A user of tenant A with no role and no grant.</summary>
    public static readonly Guid NoRoleA = Guid.Parse("aaaaaaaa-0000-4000-8000-0000000000cc");

    /// <summary>A user of tenant A who may read applications and nothing else.</summary>
    public static readonly Guid ReaderA = Guid.Parse("aaaaaaaa-0000-4000-8000-0000000000dd");

    /// <summary>What the operator of these tests proves itself with.</summary>
    public const string OperatorCredential = "test-credential-of-the-operator-0123456789";

    private readonly WebApplication _app;
    private readonly bool _network;
    private readonly TestTokenIssuer _issuer = new();

    private sealed class Context(DbContextOptions<Context> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
        : EolentDbContext(options, tenant, catalog, models);

    private sealed class Tenants : ITenantDirectory
    {
        private static readonly TenantInfo[] All = [new(TenantA, "alpha", TenantStatus.Active, "Alpha"), new(TenantB, "beta", TenantStatus.Active, "Beta")];

        public Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Id == id));

        public Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Slug == slug));
    }

    /// <summary>Builds and starts the host.</summary>
    public ApplicationsApiHost(string connection, bool network = false)
    {
        var builder = WebApplication.CreateBuilder();
        if (network)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }
        else
        {
            builder.WebHost.UseTestServer();
        }

        _network = network;
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(Faults);
        builder.Services.AddEolent(modules =>
        {
            modules.AddModule(new AuditModule());
            modules.AddModule(new ApplicationsModule());
        });
        Clock = new TestClock();
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddSingleton<ISignInClients>(SignIn);
        builder.Services.AddEolentDataProtection(new EolentDataProtectionOptions { ApplicationName = "applications-tests", KeysPath = Directory.CreateTempSubdirectory("applications-tests").FullName });
        Uploads = Directory.CreateTempSubdirectory("applications-uploads").FullName;
        builder.Configuration["Applications:UploadsPath"] = Uploads;
        builder.Configuration[OperatorEndpoints.CredentialKey] = OperatorCredential;
        builder.Services.AddEolentTenancy();
        builder.Services.AddSingleton<ITenantDirectory, Tenants>();
        builder.Services.AddEolentAuthorization();
        var grants = new InMemoryGrantStore();
        grants.Set(AdminA, TenantA, true);
        grants.Set(AdminB, TenantB, true);
        grants.Set(ReaderA, TenantA, false, "Applications.Applications.Read");
        builder.Services.AddSingleton<IGrantStore>(grants);
        builder.Services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        builder.Services.AddSingleton<ISettingStore, InMemorySettingStore>();
        builder.Services.AddEolentSettings();
        builder.Services.AddEolentListQueries();
        builder.Services.AddEolentData<Context>((_, options) => options.UseEolentPostgreSql(connection));
        builder.Services.AddEolentAudit();
        builder.Services.AddEolentTestAuthentication(_issuer);
        _app = builder.Build();
        _app.UseEolentProblemDetails();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseEolentAuthenticationCheck();
        _app.UseEolentTenancy();
        _app.UseEolentAuthorization();
        _app.MapEolentApplications();
        using (var scope = _app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<Context>().Database.EnsureCreated();
        }

        Connection = connection;
        _app.StartAsync().GetAwaiter().GetResult();
    }

    /// <summary>The connection string of this host's database.</summary>
    public string Connection { get; }

    /// <summary>The folder of the uploaded archives.</summary>
    public string Uploads { get; }

    /// <summary>The errors the module wrote to the log, which no answer shows.</summary>
    public FaultLog Faults { get; } = new();

    /// <summary>The identity provider of the test: projects and clients in memory.</summary>
    public FakeSignInClients SignIn { get; } = new();

    /// <summary>The clock of the host.</summary>
    public TestClock Clock { get; }

    /// <summary>A client that sends the token of <paramref name="subject"/>, a user of <paramref name="tenant"/>.</summary>
    public HttpClient Client(Guid subject, Guid tenant)
    {
        var client = _network ? new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) } : _app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.Issue(new TestPrincipal("test", subject, tenant)));
        return client;
    }

    /// <summary>Sets a configuration value of the running host (read when a request needs it).</summary>
    public void Configure(string key, string? value) => _app.Configuration[key] = value;

    /// <summary>A client with no token at all, for the tenant alpha.</summary>
    public HttpClient Anonymous()
    {
        var client = _network ? new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) } : _app.GetTestClient();

        // This test host resolves tenants (the real host is a single deployment and ignores the header).
        client.DefaultRequestHeaders.Add("X-Eolent-Tenant", TenantA.ToString());
        return client;
    }

    /// <summary>A client for the internal API.</summary>
    public HttpClient Operator(string? credential = OperatorCredential)
    {
        var client = _network ? new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) } : _app.GetTestClient();
        if (credential is not null)
        {
            client.DefaultRequestHeaders.Add(OperatorEndpoints.CredentialHeader, credential);
        }

        return client;
    }

    /// <summary>A client for the internal API whose calls go through a handler of the test (to lose an answer, or to see what is sent). Not for a network host.</summary>
    public HttpClient OperatorThrough(Func<HttpMessageHandler, HttpMessageHandler> wrap)
    {
        ArgumentNullException.ThrowIfNull(wrap);
        var server = _app.GetTestServer();
        var client = new HttpClient(wrap(server.CreateHandler())) { BaseAddress = server.BaseAddress };
        client.DefaultRequestHeaders.Add(OperatorEndpoints.CredentialHeader, OperatorCredential);
        return client;
    }

    /// <summary>Runs code with the services of a request of <paramref name="tenant"/>.</summary>
    public async Task<T> InTenantAsync<T>(Guid tenant, Func<IServiceProvider, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var scope = AmbientTenantContext.Use(tenant);
        await using var services = _app.Services.CreateAsyncScope();
        return await work(services.ServiceProvider);
    }

    /// <summary>A JSON body.</summary>
    public static StringContent Json(object body, string contentType = "application/json") => new(JsonSerializer.Serialize(body), Encoding.UTF8, contentType);

    /// <summary>The JSON of a response.</summary>
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _issuer.Dispose();
    }
}

/// <summary>A clock that a test moves; it never stands still between two readings, like a real one.</summary>
public sealed class TestClock : TimeProvider
{
    private long _ticks = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero).UtcTicks;

    /// <summary>Moves the time forward.</summary>
    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
}

/// <summary>Keeps what this module logs as an error.</summary>
public sealed class FaultLog : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _entries = new();

    /// <summary>The errors.</summary>
    public IReadOnlyCollection<string> Entries => _entries;

    public ILogger CreateLogger(string categoryName) => new Writer(categoryName.StartsWith("EolentHosting.", StringComparison.Ordinal) ? _entries : null);

    public void Dispose()
    {
    }

    private sealed class Writer(ConcurrentQueue<string>? entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => entries is not null && logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                entries!.Enqueue(formatter(state, exception) + Environment.NewLine + exception);
            }
        }
    }
}
