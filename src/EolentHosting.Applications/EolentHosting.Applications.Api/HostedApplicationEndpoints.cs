using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EolentHosting.Applications.Api;

/// <summary>An application as the API shows it. <c>address</c> is the one under the root domain (N1), null when the installation has none.</summary>
public sealed record HostedApplicationResponse(
    Guid Id,
    string Name,
    string Slug,
    string TenancyMode,
    string SignInMode,
    int MemoryMegabytes,
    int DatabaseMegabytes,
    string Egress,
    string WantedState,
    string ObservedState,
    DateTimeOffset? ObservedAt,
    long? DatabaseBytes,
    long? KeyRingBytes,
    bool HasUndeployedChanges,
    string? Address,
    SignInClientResponse? SignInClient,
    string Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The sign-in client that was made for a hosted application at the identity provider. There is no secret: it is a public client.</summary>
/// <param name="ProjectId">The project; its id is the audience of the access tokens.</param>
/// <param name="ClientId">The web client in it.</param>
public sealed record SignInClientResponse(string ProjectId, string ClientId);

/// <summary>The server as the operator last reported it (A6, T12).</summary>
/// <param name="Server">Its name.</param>
/// <param name="ReportedAt">When, by the operator's clock.</param>
/// <param name="MemoryTotalBytes">Its memory.</param>
/// <param name="MemoryFreeBytes">The free part.</param>
/// <param name="LimitsMegabytes">The sum of the limits of what runs.</param>
/// <param name="LimitsExceedMemory">The warning of A6: the limits are more than the memory.</param>
public sealed record ServerResponse(string Server, DateTimeOffset ReportedAt, long MemoryTotalBytes, long MemoryFreeBytes, int LimitsMegabytes, bool LimitsExceedMemory);

/// <summary>The envelope of a list (spec/api-conventions.md section 5).</summary>
public sealed record HostedApplicationListResponse(IReadOnlyList<HostedApplicationResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>The operations of an application itself. Each is declared once, with <c>EolentOperation</c>: the OpenAPI description and the manifest <c>operations</c> are generated from these declarations.</summary>
public static class HostedApplicationEndpoints
{
    private const string Module = ApplicationsEndpoints.Module;

    private const string CursorPurpose = "applications-applications";

    private static readonly ListQuerySpec Spec = Lists.NewestFirst(searchable: true);

    /// <summary>Maps the operations.</summary>
    public static IEndpointRouteBuilder MapHostedApplicationOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/applications", (Func<HttpContext, HostedApplicationService, InstallationSettings, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Applications.Applications.Read")
            .EolentOperation(Module, "applicationsApplicationsList", Tenancy.TenantScoped, nameof(HostedApplication), "The applications of this installation.")
            .EolentList(Spec)
            .Produces<HostedApplicationListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/applications", (Func<HttpContext, HostedApplicationService, InstallationSettings, Task<IResult>>)CreateAsync)
            .RequirePermission("Applications.Applications.Create")
            .EolentOperation(Module, "applicationsApplicationsCreate", Tenancy.TenantScoped, nameof(HostedApplication), "Create an application. Its short name (slug) never changes; its database password, and its token signing key when it has its own accounts, are generated.")
            .Idempotent()
            .Accepts<CreateHostedApplication>("application/json")
            .EmitsETag()
            .Produces<HostedApplicationResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/applications/{applicationId}", (Func<string, HttpContext, HostedApplicationService, InstallationSettings, Task<IResult>>)GetAsync)
            .RequirePermission("Applications.Applications.Read")
            .EolentOperation(Module, "applicationsApplicationsGet", Tenancy.TenantScoped, nameof(HostedApplication), "One application.")
            .EmitsETag()
            .Produces<HostedApplicationResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/applications/{applicationId}", (Func<string, HttpContext, HostedApplicationService, InstallationSettings, Task<IResult>>)UpdateAsync)
            .RequirePermission("Applications.Applications.Manage")
            .EolentOperation(Module, "applicationsApplicationsUpdate", Tenancy.TenantScoped, nameof(HostedApplication), "Change the name, the memory limit, the size limit of the database or, before the first deployment, the modes of an application (JSON Merge Patch).")
            .Accepts<UpdateHostedApplication>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<HostedApplicationResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/server", (Func<HttpContext, IServerReportStore, Task<IResult>>)ServerAsync)
            .RequirePermission("Applications.Applications.Read")
            .EolentOperation(Module, "applicationsServerGet", Tenancy.TenantScoped, nameof(ServerReport), "The server as the operator last reported it: its memory next to the sum of the limits of what runs (a warning when the limits are more), and when it was reported. Not found until the first report.")
            .Produces<ServerResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static async Task<IResult> ServerAsync(HttpContext context, IServerReportStore reports)
    {
        var all = await reports.ListAsync(context.RequestAborted).ConfigureAwait(false);
        var report = all.Count > 0 ? all[0] : throw EolentException.NotFound();
        return Results.Ok(new ServerResponse(report.Server, report.ReportedAt, report.MemoryTotalBytes, report.MemoryFreeBytes, report.LimitsMegabytes, report.LimitsMegabytes * 1024L * 1024 > report.MemoryTotalBytes));
    }

    /// <summary>The address under the root domain (N1).</summary>
    internal static string? Address(HostedApplication entity, string? rootDomain) => rootDomain is null ? null : $"https://{entity.Slug}.{rootDomain}";

    internal static HostedApplicationResponse Show(HostedApplication entity, string? rootDomain) => new(
        entity.Id,
        entity.Name,
        entity.Slug,
        entity.TenancyMode,
        entity.SignInMode,
        entity.MemoryMegabytes,
        entity.DatabaseMegabytes,
        entity.Egress,
        entity.WantedState,
        entity.ObservedState,
        entity.ObservedAt,
        entity.DatabaseBytes,
        entity.KeyRingBytes,
        entity.HasUndeployedChanges,
        Address(entity, rootDomain),
        entity.SignInProjectId is { } project && entity.SignInClientId is { } client ? new SignInClientResponse(project, client) : null,
        entity.Version,
        entity.CreatedAt,
        entity.UpdatedAt);

    private static async Task<IResult> CreateAsync(HttpContext context, HostedApplicationService service, InstallationSettings settings)
    {
        var request = await context.ReadBodyAsync<CreateHostedApplication>().ConfigureAwait(false);
        var entity = await service.CreateAsync(request, VerifiedEmail(context.User), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Created($"/api/v1/applications/{entity.Id}", Show(entity, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)));
    }

    // The creator's address, only when the identity provider says it is verified (the first administrator of a hosted application is invited with it).
    private static string? VerifiedEmail(System.Security.Claims.ClaimsPrincipal user)
        => string.Equals(user.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase) ? user.FindFirst("email")?.Value : null;

    private static async Task<IResult> GetAsync(string applicationId, HttpContext context, HostedApplicationService service, InstallationSettings settings)
    {
        var entity = await service.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Ok(Show(entity, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)));
    }

    private static async Task<IResult> UpdateAsync(string applicationId, HttpContext context, HostedApplicationService service, InstallationSettings settings)
    {
        var entity = await service.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted).ConfigureAwait(false);

        // The precondition comes before the body is looked at: a stale or missing If-Match is 412 or 428 whatever the body says.
        context.Request.CheckIfMatch(entity);
        var patch = await context.ReadBodyAsync<JsonElement>().ConfigureAwait(false);
        if (patch.ValueKind != JsonValueKind.Object)
        {
            throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        }

        if (patch.TryGetProperty("slug", out var slug) && !(slug.ValueKind == JsonValueKind.String && slug.GetString() == entity.Slug))
        {
            // Said, not ignored: the short name never changes (A1).
            throw new EolentValidationException([ValidationItem.Invalid("/slug")]);
        }

        if (patch.TryGetProperty("egress", out _))
        {
            // Said, not ignored: it is set from the plan, at its own endpoint and with its own permission.
            throw new EolentValidationException([ValidationItem.Invalid("/egress")]);
        }

        // A property that is absent is left alone; none of them can be cleared.
        var change = new UpdateHostedApplication(Text(patch, "name"), Text(patch, "tenancyMode"), Text(patch, "signInMode"), Number(patch, "memoryMegabytes"), Number(patch, "databaseMegabytes"));
        await service.UpdateAsync(entity, change, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Ok(Show(entity, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)));
    }

    private static string? Text(JsonElement patch, string name)
        => !patch.TryGetProperty(name, out var value) ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString()
            : throw new EolentValidationException([value.ValueKind == JsonValueKind.Null ? ValidationItem.Required("/" + name) : ValidationItem.Invalid("/" + name)]);

    private static int? Number(JsonElement patch, string name)
        => !patch.TryGetProperty(name, out var value) ? null
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
            : throw new EolentValidationException([value.ValueKind == JsonValueKind.Null ? ValidationItem.Required("/" + name) : ValidationItem.Invalid("/" + name)]);

    private static async Task<IResult> ListAsync(HttpContext context, HostedApplicationService service, InstallationSettings settings, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        Lists.CheckSort(request);
        var root = await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false);
        if (request.Search is { } text)
        {
            // A search is one page of the first matches in its own order: what does not apply to it is refused, not ignored.
            if (request.Cursor is not null || request.IncludeTotal || context.Request.Query.ContainsKey("sort"))
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter(request.Cursor is not null ? "cursor" : request.IncludeTotal ? "includeTotal" : "sort")]);
            }

            var found = await service.FindAsync(text, request.Limit, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new HostedApplicationListResponse([.. found.Select(e => Show(e, root))], null));
        }

        var after = Lists.After(codec, CursorPurpose, request);
        int? total = request.IncludeTotal ? await service.CountAsync(context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, context.RequestAborted).ConfigureAwait(false);
        var next = page.HasMore ? Lists.Next(codec, CursorPurpose, request, page.Items[^1].CreatedAt, page.Items[^1].Id) : null;
        return Results.Json(new HostedApplicationListResponse([.. page.Items.Select(e => Show(e, root))], next, total));
    }
}

/// <summary>Lists of this module are newest first and nothing else; the cursor is the last item.</summary>
internal static class Lists
{
    public static ListQuerySpec NewestFirst(bool searchable = false) => new() { Sortable = ["createdAt"], DefaultSort = new ListSort("createdAt", Descending: true), Searchable = searchable };

    public static void CheckSort(ListRequest request)
    {
        if (request.Sort.Count > 1 || request.Sort[0] is not { Property: "createdAt", Descending: true })
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
        }
    }

    public static ListPosition? After(ListCursorCodec codec, string purpose, ListRequest request)
    {
        if (request.Cursor is null)
        {
            return null;
        }

        var position = codec.Decode(purpose, request, request.Cursor);
        return position is { Count: 2 } && Guid.TryParse(position[1], out var id)
            && DateTimeOffset.TryParse(position[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created)
            ? new ListPosition(created, id)
            : throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
    }

    public static string Next(ListCursorCodec codec, string purpose, ListRequest request, DateTimeOffset created, Guid id)
        => codec.Encode(purpose, request, [created.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), id.ToString()]);
}

/// <summary>Reading a request.</summary>
internal static class Requests
{
    // An id that is not a UUID names nothing, like an id of another tenant: the same 404.
    public static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw EolentException.NotFound();

    // A body that is not JSON is a Malformed validation error (the problem-details middleware); so is a body that is the word null.
    public static async Task<T> ReadBodyAsync<T>(this HttpContext context)
        => await JsonSerializer.DeserializeAsync<T>(context.Request.Body, JsonSerializerOptions.Web, context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
}
