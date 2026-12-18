using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace EolentHosting.Applications.Api;

/// <summary>What a closed application may reach (egress block plan).</summary>
/// <param name="Default">The mode of a new application.</param>
/// <param name="Hosts">The hosts on the list, with the reason of each one that was added for a sign-in.</param>
/// <param name="Invalid">Entries of the stored list that are not host names; they are not passed on.</param>
public sealed record EgressResponse(string Default, IReadOnlyList<EgressHostResponse> Hosts, IReadOnlyList<string> Invalid);

/// <summary>One host of the list.</summary>
/// <param name="Host">The host name.</param>
/// <param name="ForApplication">The short name of the application whose sign-in it is; null for an entry that the installation's list holds.</param>
public sealed record EgressHostResponse(string Host, string? ForApplication);

/// <summary>What a client sends to replace the installation's list.</summary>
/// <param name="Hosts">The exact host names (at most 200).</param>
public sealed record SetEgressHosts(IReadOnlyList<string>? Hosts);

/// <summary>What a client sends to set the egress mode of an application.</summary>
/// <param name="Mode"><c>open</c> or <c>closed</c>.</param>
public sealed record SetEgressMode(string? Mode);

/// <summary>The operations on egress: the list, and the mode of an application.</summary>
public static class EgressEndpoints
{
    private const string Module = ApplicationsEndpoints.Module;

    /// <summary>Maps them.</summary>
    public static IEndpointRouteBuilder MapEgressOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/egress", (Func<HttpContext, EgressList, InstallationSettings, Task<IResult>>)GetAsync)
            .RequirePermission("Applications.Applications.Read")
            .EolentOperation(Module, "applicationsEgressGet", Tenancy.TenantScoped, nameof(HostedApplication), "The mode that a new application gets and the hosts that closed applications may reach: the installation's list and, for each closed application that signs in at the installation's own identity provider, its host.")
            .Produces<EgressResponse>(StatusCodes.Status200OK);
        endpoints.MapPut("/api/v1/egress/allowed-hosts", (Func<HttpContext, EgressList, EgressRequests, InstallationSettings, ISettings, IUnitOfWork, Task<IResult>>)SetHostsAsync)
            .RequirePermission("Applications.Egress.Manage")
            .EolentOperation(Module, "applicationsEgressHostsSet", Tenancy.TenantScoped, nameof(HostedApplication), "Replace the installation's list of hosts that closed applications may reach. Every name is checked first: an address, a wildcard, a port or a path is refused with 400 and the position of the name, and nothing is stored.")
            .Accepts<SetEgressHosts>("application/json")
            .Produces<EgressResponse>(StatusCodes.Status200OK);
        endpoints.MapPut("/api/v1/applications/{applicationId}/egress", (Func<string, HttpContext, HostedApplicationService, InstallationSettings, Task<IResult>>)SetModeAsync)
            .RequirePermission("Applications.Egress.Manage")
            .EolentOperation(Module, "applicationsEgressModeSet", Tenancy.TenantScoped, nameof(HostedApplication), "Set whether an application may reach the internet (open or closed). It is the plan that decides, so this is not part of changing an application; it takes effect with the next deployment.")
            .Accepts<SetEgressMode>("application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<HostedApplicationResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static async Task<EgressResponse> ShowAsync(EgressList list, InstallationSettings settings, System.Threading.CancellationToken cancellationToken)
    {
        var (entries, invalid) = await list.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new EgressResponse(await settings.EgressDefaultAsync(cancellationToken).ConfigureAwait(false), [.. entries.Select(static e => new EgressHostResponse(e.Host, e.Application))], invalid);
    }

    private static async Task<IResult> GetAsync(HttpContext context, EgressList list, InstallationSettings settings)
        => Results.Ok(await ShowAsync(list, settings, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> SetHostsAsync(HttpContext context, EgressList list, EgressRequests requests, InstallationSettings settings, [FromServices] ISettings store, [FromServices] IUnitOfWork unit)
    {
        var request = await context.ReadBodyAsync<SetEgressHosts>().ConfigureAwait(false);
        var hosts = request.Hosts ?? throw new EolentValidationException([ValidationItem.Required("/hosts")]);
        if (hosts.Count > EgressHosts.MaxCount)
        {
            throw new EolentValidationException([ValidationItem.Invalid("/hosts")]);
        }

        // All or nothing: the first name that is not a plain host name stops it, and the answer says which one.
        var problems = new List<ValidationItem>();
        var valid = new List<string>();
        for (var i = 0; i < hosts.Count; i++)
        {
            if (EgressHosts.Normalize(hosts[i]) is { } host)
            {
                valid.Add(host);
            }
            else
            {
                problems.Add(ValidationItem.Invalid($"/hosts/{i}"));
            }
        }

        if (problems.Count > 0)
        {
            throw new EolentValidationException(problems);
        }

        await store.SetAsync(InstallationSettings.EgressAllowedHosts, SettingLevel.Tenant, EgressHosts.Join(valid), null, context.RequestAborted).ConfigureAwait(false);
        // The list is saved whether or not anything runs that uses it; the task is asked for only when something does.
        _ = await requests.RequestForListAsync(context.RequestAborted).ConfigureAwait(false);
        await unit.CommitAsync(context.RequestAborted).ConfigureAwait(false);

        return Results.Ok(await ShowAsync(list, settings, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> SetModeAsync(string applicationId, HttpContext context, HostedApplicationService service, InstallationSettings settings)
    {
        var entity = await service.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(entity);
        var request = await context.ReadBodyAsync<SetEgressMode>().ConfigureAwait(false);
        if (request.Mode is null)
        {
            throw new EolentValidationException([ValidationItem.Required("/mode")]);
        }

        await service.SetEgressAsync(entity, request.Mode, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Ok(HostedApplicationEndpoints.Show(entity, await settings.RootDomainAsync(context.RequestAborted).ConfigureAwait(false)));
    }
}
