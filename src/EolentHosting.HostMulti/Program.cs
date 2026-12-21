using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Eolent.Audit.Api;
using Eolent.Identity.Api;
using Eolent.Jobs.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Modules;
using Eolent.Localization.Api;
using Eolent.Settings.Api;
using Eolent.Tenants.Api;
using EolentHosting.Applications.Api;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// A starting host for one organisation (a single deployment, hub ADR 0017): identity, tenancy, permissions, audit with its read API, localization and the OpenAPI description, with an empty list of your own modules.
// All data belongs to one built-in tenant (Eolent:Tenancy:BuiltInTenantId); there is no tenants module, no tenant resolution and no host operator. Authentication validates the tokens of your identity provider
// (Authentication:Authority and :Audience in the configuration), which need no tenant claim; the identity module maps each token to a user. The users, roles and grants are in the database (set
// Identity:Bootstrap:TenantAdministrators for the first administrators); the stores for settings and features are in memory.
var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration["APP_CONNECTION"] ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=app_dev";

// Logs: a line written while a request runs carries its trace id (the one the problem details quote). In Production the console writes JSON (appsettings.Production.json).
builder.Logging.Configure(options => options.ActivityTrackingOptions = ActivityTrackingOptions.SpanId | ActivityTrackingOptions.TraceId | ActivityTrackingOptions.ParentId);

// Telemetry is off until an OTLP endpoint is configured (OTEL_EXPORTER_OTLP_ENDPOINT, and OTEL_SERVICE_NAME to rename the service): then traces and metrics of the requests, the outgoing HTTP calls and the database are exported.
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(string.IsNullOrWhiteSpace(builder.Configuration["OTEL_SERVICE_NAME"]) ? "EolentHosting" : builder.Configuration["OTEL_SERVICE_NAME"]!))
        .WithTracing(tracing => tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsql())
        .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsqlInstrumentation())
        .UseOtlpExporter();
}

builder.Services.AddEolent(modules =>
{
    modules.AddModule(new IdentityModule());
    modules.AddModule(new AuditModule());
    modules.AddModule(new LocalizationModule());
    // The values of the settings that modules declare, in the database (/api/v1/settings); a secret setting is encrypted with the key ring below.
    modules.AddModule(new SettingsModule());
    // One tenant per customer (the hosting service). The public single-tenant host is EolentHosting.Host.
    modules.AddModule(new TenantsModule());
    // The background jobs of the modules and their runs (/api/v1/jobs).
    modules.AddModule(new JobsModule());

    modules.AddModule(new ApplicationsModule());
    // Your modules go here, one line each: modules.AddModule(new BillingModule());
});
// Eolent:Tenancy in appsettings.json: Mode Single and the id of the built-in tenant, which all the data belongs to (keep it: changing it hides the data written so far).
builder.Services.AddEolentTenancy(builder.Configuration.GetSection("Eolent:Tenancy"));
builder.Services.AddEolentAuthorization();
builder.Services.AddEolentPermissionTenantSwitch();
builder.Services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
builder.Services.AddEolentSettings();
// The scheduler. A run is kept for a week: one job runs every minute.
builder.Services.AddEolentJobs(options =>
{
    options.RunRetention = TimeSpan.FromDays(7);
    builder.Configuration.GetSection("Jobs").Bind(options);
});
builder.Services.AddEolentListQueries();
// The Data Protection key ring that encrypts secrets and list cursors: Eolent:DataProtection:KeysPath keeps it on a volume (deploy/compose.yaml), and backup.sh copies it at each backup into a folder of its own.
// A Production host that stores secrets refuses to start without it.
builder.Services.AddEolentDataProtection(builder.Configuration);
builder.Services.AddEolentData<HostContext>((_, options) => options.UseEolentPostgreSql(connection));
builder.Services.AddEolentAudit();
// The outbox keeps what it delivered for Outbox:RetainDelivered (7 days by default; zero keeps it for ever) and then deletes it, so the table does not grow without limit; Outbox:PruneInterval and Outbox:PruneBatchSize tune it.
builder.Services.AddEolentOutbox(options => builder.Configuration.GetSection("Outbox").Bind(options));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    // The claims keep the names of the token (sub, tenant_id, ...): the kernel reads them as they are.
    options.MapInboundClaims = false;
    options.Authority = builder.Configuration["Authentication:Authority"];
    options.Audience = builder.Configuration["Authentication:Audience"];
    // A provider on plain http is accepted in development only (the reference identity provider of deploy/reference-idp in eolent-dotnet runs on http://localhost:8080); elsewhere the authority must be https.
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
});

var app = builder.Build();

app.UseEolentProblemDetails();
app.UseRouting();
app.UseAuthentication();
app.UseEolentAuthenticationCheck();
app.UseEolentTenancy();
app.UseEolentAuthorization();
// /health/live and /health/ready: for the proxy, the container runtime and the operator (no token, no tenant, a fixed body).
app.MapEolentHealth();
app.MapEolentIdentity();
app.MapEolentLocalization();
app.MapEolentAudit();
app.MapEolentSettings();
app.MapEolentTenants();
app.MapEolentJobs();

app.MapEolentApplications();
// Your modules' operations go here, one line each: app.MapEolentBilling();
void Describe(OpenApiOptions options) => options.Title = "EolentHosting";
app.MapEolentOpenApi(Describe);

// `dotnet run -- --manifests=check` fails when a module's manifest does not list exactly the operations its endpoints declare (it does not need a database).
if (args.FirstOrDefault(static a => a.StartsWith("--manifests=", StringComparison.Ordinal)) is "--manifests=check")
{
    var problems = ManifestOperations.Check(OpenApiDocument.Operations(((IEndpointRouteBuilder)app).DataSources), app.Services.GetRequiredService<IModuleCatalog>());
    foreach (var problem in problems)
    {
        Console.Error.WriteLine(problem);
    }

    Console.WriteLine(problems.Count == 0 ? "The manifest operations match the code." : $"{problems.Count} problem(s).");
    return problems.Count == 0 ? 0 : 1;
}

// `dotnet run -- --openapi=<file>` writes the API description to the file and exits (it needs no database and no identity provider): `eolent web sync` uses it to type the web project's client. It describes
// what the host serves, as /openapi/v1.json does (a single deployment leaves out its host-only operations).
if (args.FirstOrDefault(static a => a.StartsWith("--openapi=", StringComparison.Ordinal)) is { } openApiArgument)
{
    var description = new OpenApiOptions();
    Describe(description);
    var path = Path.GetFullPath(openApiArgument["--openapi=".Length..]);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, OpenApiDocument.Build(((IEndpointRouteBuilder)app).DataSources, description, OpenApiDocument.ServedOperations(app.Services)).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"The API description is in {path}.");
    return 0;
}

// `dotnet run -- --migrate` (the deployment runs the image with it before the host starts) applies the application's migrations to the database and exits: 0 when the schema is current, 1 with the reason when it cannot be (no migration yet,
// a database that was made from the model, a database that does not answer). It needs the database and nothing else: no identity provider settings, and none of the hosted services start.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        // No migration yet would "succeed" without creating a table: that is a failed deployment, not a current schema.
        if (!scope.ServiceProvider.GetRequiredService<HostContext>().Database.GetMigrations().Any())
        {
            Console.Error.WriteLine("The migrations were not applied: the application has no migration yet (run `eolent migrations add Initial`).");
            return 1;
        }
    }

    try
    {
        await EolentDatabase.MigrateAsync<HostContext>(app.Services);
        Console.WriteLine("The database is up to date.");
        return 0;
    }
#pragma warning disable CA1031 // The reason goes to the operator whatever it is.
    catch (Exception exception)
#pragma warning restore CA1031
    {
        Console.Error.WriteLine("The migrations were not applied: " + exception.Message);
        return 1;
    }
}

// A host that cannot validate tokens would answer every request with 401: say so at startup.
if (!Uri.TryCreate(builder.Configuration["Authentication:Authority"], UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(builder.Configuration["Authentication:Audience"]))
{
    throw new InvalidOperationException("Set Authentication:Authority (an absolute URL) and Authentication:Audience (appsettings.json or the environment) to the issuer and the audience of your identity provider.");
}

// Without it every upload would fail, and only then.
if (string.IsNullOrWhiteSpace(builder.Configuration["Applications:UploadsPath"]))
{
    throw new InvalidOperationException("Set Applications:UploadsPath (the environment: Applications__UploadsPath) to the folder for uploaded source archives, a volume of its own in a deployment.");
}

// In development the host builds its schema the way a deployment does as soon as the application has a migration (`eolent migrations add Initial`), and from the model (EnsureCreated) while it has none. A database that EnsureCreated made
// cannot be migrated: drop it once after adding the first migration. Elsewhere the schema comes from `--migrate` (docs/data-layer.md and docs/plans/deployment-kit.md of eolent-dotnet).
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var context = scope.ServiceProvider.GetRequiredService<HostContext>();
    if (context.Database.GetMigrations().Any())
    {
        await EolentDatabase.MigrateAsync<HostContext>(app.Services);
    }
    else
    {
        await context.Database.EnsureCreatedAsync();
    }
}

await app.RunAsync();
return 0;
