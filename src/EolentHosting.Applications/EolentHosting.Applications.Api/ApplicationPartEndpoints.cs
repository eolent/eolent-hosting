using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EolentHosting.Applications.Api;

/// <summary>A setting with its value.</summary>
public sealed record ApplicationSettingResponse(Guid Id, string Name, string Value, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The settings of an application; an application has few, so one page.</summary>
public sealed record ApplicationSettingListResponse(IReadOnlyList<ApplicationSettingResponse> Items, string? NextCursor);

/// <summary>A secret: that it is set and when, never its value (C1). <c>generated</c>: the system made it and people cannot change it (C3).</summary>
public sealed record ApplicationSecretResponse(Guid Id, string Name, bool Generated, DateTimeOffset SetAt, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The secrets of an application, without values.</summary>
public sealed record ApplicationSecretListResponse(IReadOnlyList<ApplicationSecretResponse> Items, string? NextCursor);

/// <summary>An own domain. It is routed only when <c>state</c> is <c>Active</c> (N3).</summary>
public sealed record ApplicationDomainResponse(
    Guid Id,
    string HostName,
    string State,
    bool IsPrimary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CheckedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CheckNote,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ChecksEndAt,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The own domains of an application.</summary>
public sealed record ApplicationDomainListResponse(IReadOnlyList<ApplicationDomainResponse> Items, string? NextCursor);

/// <summary>The settings, secrets and own domains of an application. They exist only with it, so their addresses are below its own.</summary>
public static class ApplicationPartEndpoints
{
    private const string Module = ApplicationsEndpoints.Module;
    private const string Root = "/api/v1/applications/{applicationId}";
    private const string Read = "Applications.Applications.Read";
    private const string ManageSettings = "Applications.Settings.Manage";
    private const string ManageDomains = "Applications.Domains.Manage";

    /// <summary>Maps the operations.</summary>
    public static IEndpointRouteBuilder MapApplicationPartOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet(Root + "/configuration", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
                Results.Json(await parts.ConfigurationAsync(await Application(applicationId, context, applications).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false)))
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsConfigurationGet", Tenancy.TenantScoped, nameof(HostedApplication), "What an application is configured with: the names of its settings and secrets, the required settings that are missing, and whether a change waits for a deployment. No value.")
            .Produces<ApplicationConfiguration>(StatusCodes.Status200OK);
        MapSettings(endpoints);
        MapSecrets(endpoints);
        MapDomains(endpoints);
        return endpoints;
    }

    private static void MapSettings(IEndpointRouteBuilder endpoints)
    {
        const string entity = nameof(ApplicationSetting);
        endpoints.MapGet(Root + "/settings", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var items = await parts.SettingsAsync(await Application(applicationId, context, applications).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                return Results.Json(new ApplicationSettingListResponse([.. items.Select(Show)], null));
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSettingsList", Tenancy.TenantScoped, entity, "The settings of an application with their values.")
            .Produces<ApplicationSettingListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost(Root + "/settings", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var setting = await parts.AddSettingAsync(application, await context.ReadBodyAsync<CreateApplicationValue>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                context.Response.SetETag(setting);
                return Results.Json(Show(setting), statusCode: StatusCodes.Status201Created);
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSettingsCreate", Tenancy.TenantScoped, entity, "Add a setting. It takes effect with the next deployment.")
            .Accepts<CreateApplicationValue>("application/json")
            .EmitsETag()
            .Produces<ApplicationSettingResponse>(StatusCodes.Status201Created);
        endpoints.MapPatch(Root + "/settings/{settingId}", async (string applicationId, string settingId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var setting = Find(await parts.SettingsAsync(application, context.RequestAborted).ConfigureAwait(false), settingId, static s => s.Id);
                context.Request.CheckIfMatch(setting);
                await parts.ChangeAsync(application, setting, await context.ReadBodyAsync<UpdateApplicationValue>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                context.Response.SetETag(setting);
                return Results.Json(Show(setting));
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSettingsUpdate", Tenancy.TenantScoped, entity, "Change the value of a setting. It takes effect with the next deployment.")
            .Accepts<UpdateApplicationValue>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ApplicationSettingResponse>(StatusCodes.Status200OK);
        endpoints.MapDelete(Root + "/settings/{settingId}", async (string applicationId, string settingId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var setting = Find(await parts.SettingsAsync(application, context.RequestAborted).ConfigureAwait(false), settingId, static s => s.Id);
                context.Request.CheckIfMatch(setting);
                await parts.RemoveAsync(application, setting, context.RequestAborted).ConfigureAwait(false);
                return Results.NoContent();
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSettingsDelete", Tenancy.TenantScoped, entity, "Clear a setting. It takes effect with the next deployment.")
            .RequiresIfMatch()
            .Produces(StatusCodes.Status204NoContent);
    }

    private static void MapSecrets(IEndpointRouteBuilder endpoints)
    {
        const string entity = nameof(ApplicationSecret);
        endpoints.MapGet(Root + "/secrets", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var items = await parts.SecretsAsync(await Application(applicationId, context, applications).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                return Results.Json(new ApplicationSecretListResponse([.. items.Select(Show)], null));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsSecretsList", Tenancy.TenantScoped, entity, "The secrets of an application: their names and when they were set, never a value.")
            .Produces<ApplicationSecretListResponse>(StatusCodes.Status200OK);

        // Not Idempotent(): the platform would keep a fingerprint of the body, which holds the secret. A repeat is refused because the name exists.
        endpoints.MapPost(Root + "/secrets", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var secret = await parts.AddSecretAsync(application, await context.ReadBodyAsync<CreateApplicationValue>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                context.Response.SetETag(secret);
                return Results.Json(Show(secret), statusCode: StatusCodes.Status201Created);
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSecretsCreate", Tenancy.TenantScoped, entity, "Add a secret. The answer does not hold the value, and nothing returns it later. It takes effect with the next deployment.")
            .Accepts<CreateApplicationValue>("application/json")
            .EmitsETag()
            .Produces<ApplicationSecretResponse>(StatusCodes.Status201Created);
        endpoints.MapPatch(Root + "/secrets/{secretId}", async (string applicationId, string secretId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var secret = Find(await parts.SecretsAsync(application, context.RequestAborted).ConfigureAwait(false), secretId, static s => s.Id);
                context.Request.CheckIfMatch(secret);
                await parts.ChangeAsync(application, secret, await context.ReadBodyAsync<UpdateApplicationValue>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                context.Response.SetETag(secret);
                return Results.Json(Show(secret));
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSecretsUpdate", Tenancy.TenantScoped, entity, "Set a secret again; a generated one is refused. It takes effect with the next deployment.")
            .Accepts<UpdateApplicationValue>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ApplicationSecretResponse>(StatusCodes.Status200OK);
        endpoints.MapDelete(Root + "/secrets/{secretId}", async (string applicationId, string secretId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var secret = Find(await parts.SecretsAsync(application, context.RequestAborted).ConfigureAwait(false), secretId, static s => s.Id);
                context.Request.CheckIfMatch(secret);
                await parts.RemoveAsync(application, secret, context.RequestAborted).ConfigureAwait(false);
                return Results.NoContent();
            })
            .RequirePermission(ManageSettings)
            .EolentOperation(Module, "applicationsSecretsDelete", Tenancy.TenantScoped, entity, "Clear a secret; a generated one is refused. It takes effect with the next deployment.")
            .RequiresIfMatch()
            .Produces(StatusCodes.Status204NoContent);
    }

    private static void MapDomains(IEndpointRouteBuilder endpoints)
    {
        const string entity = nameof(ApplicationDomain);
        endpoints.MapGet(Root + "/domains", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var items = await parts.DomainsAsync(await Application(applicationId, context, applications).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                return Results.Json(new ApplicationDomainListResponse([.. items.Select(Show)], null));
            })
            .RequirePermission(Read)
            .EolentOperation(Module, "applicationsDomainsList", Tenancy.TenantScoped, entity, "The own domains of an application. The address under the root domain is not among them; the application shows it.")
            .Produces<ApplicationDomainListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost(Root + "/domains", async (string applicationId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var domain = await parts.AddDomainAsync(application, await context.ReadBodyAsync<CreateApplicationDomain>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
                context.Response.SetETag(domain);
                return Results.Json(Show(domain), statusCode: StatusCodes.Status201Created);
            })
            .RequirePermission(ManageDomains)
            .EolentOperation(Module, "applicationsDomainsCreate", Tenancy.TenantScoped, entity, "Add an own domain. It is pending until it is seen to lead to this server.")
            .Accepts<CreateApplicationDomain>("application/json")
            .EmitsETag()
            .Produces<ApplicationDomainResponse>(StatusCodes.Status201Created);
        endpoints.MapDelete(Root + "/domains/{domainId}", async (string applicationId, string domainId, HttpContext context, HostedApplicationService applications, ApplicationPartsService parts) =>
            {
                var application = await Application(applicationId, context, applications).ConfigureAwait(false);
                var domain = Find(await parts.DomainsAsync(application, context.RequestAborted).ConfigureAwait(false), domainId, static d => d.Id);
                context.Request.CheckIfMatch(domain);
                await parts.RemoveAsync(application, domain, context.RequestAborted).ConfigureAwait(false);
                return Results.NoContent();
            })
            .RequirePermission(ManageDomains)
            .EolentOperation(Module, "applicationsDomainsDelete", Tenancy.TenantScoped, entity, "Remove an own domain.")
            .RequiresIfMatch()
            .Produces(StatusCodes.Status204NoContent);
    }

    private static Task<HostedApplication> Application(string applicationId, HttpContext context, HostedApplicationService applications)
        => applications.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted);

    // Looked up among the parts of this application, so the id of another application's part is a 404.
    private static T Find<T>(IReadOnlyList<T> parts, string id, Func<T, Guid> idOf)
        where T : class, IVersioned
    {
        var wanted = Requests.ParseId(id);
        return parts.FirstOrDefault(p => idOf(p) == wanted) ?? throw EolentException.NotFound();
    }

    private static ApplicationSettingResponse Show(ApplicationSetting s) => new(s.Id, s.Name, s.Value, s.Version, s.CreatedAt, s.UpdatedAt);

    private static ApplicationSecretResponse Show(ApplicationSecret s) => new(s.Id, s.Name, s.Generated, s.SetAt, s.Version, s.CreatedAt, s.UpdatedAt);

    private static ApplicationDomainResponse Show(ApplicationDomain d) => new(d.Id, d.HostName, d.State, d.IsPrimary == true, d.CheckedAt, d.CheckNote, d.ChecksEndAt, d.Version, d.CreatedAt, d.UpdatedAt);
}
