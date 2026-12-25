using System;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace EolentHosting.Applications.Api;

/// <summary>What a command line needs to sign a person in at this installation's identity provider (B8a, C1). Nothing here is a secret.</summary>
/// <param name="Authority">The issuer of the tokens the Console accepts.</param>
/// <param name="Audience">The audience of those tokens.</param>
/// <param name="ClientId">The public client of the command line at the provider (device flow enabled).</param>
/// <param name="Scope">The scopes to ask for.</param>
public sealed record CliConfigurationResponse(string Authority, string Audience, string ClientId, string Scope);

/// <summary>
/// <c>GET /api/v1/cli/configuration</c>, without a token: <c>eolent login</c> reads it before it has one. It answers 404 until the installation's operator has set the client id
/// (<c>Applications:Cli:ClientId</c>, environment variable <c>Applications__Cli__ClientId</c>), which `eolent login` reports as "this installation does not allow the command line yet".
/// It is configuration, not a setting: a setting belongs to a tenant, and nobody is signed in here.
/// </summary>
public static class CliConfigurationEndpoint
{
    /// <summary>The configuration key of the public client's id.</summary>
    public const string ClientIdKey = "Applications:Cli:ClientId";

    /// <summary>The configuration key of the scopes; empty means <see cref="DefaultScope"/>.</summary>
    public const string ScopeKey = "Applications:Cli:Scope";

    /// <summary>The scopes asked for when none are configured.</summary>
    public const string DefaultScope = "openid profile email offline_access";

    /// <summary>The address.</summary>
    public const string Path = "/api/v1/cli/configuration";

    /// <summary>Maps the endpoint.</summary>
    public static IEndpointRouteBuilder MapCliConfiguration(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet(Path, (IConfiguration configuration) =>
            {
                var clientId = configuration[ClientIdKey];
                var authority = configuration["Authentication:Authority"];
                var audience = configuration["Authentication:Audience"];
                if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience))
                {
                    return Results.NotFound();
                }

                var scope = configuration[ScopeKey];
                return Results.Json(new CliConfigurationResponse(authority, audience, clientId, string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope));
            })
            .AllowAnonymous()
            // No tenant: the command line asks before it has a token, and a multi-tenant Console would answer 400 (a tenant is required) to every request that names none.
            // Declared like every operation under /api/v1/: the conformance check of the API description refuses an undeclared one, and the description answered 500 because of this endpoint.
            .EolentOperation(ApplicationsEndpoints.Module, "applicationsCliConfigurationGet", Tenancy.None, null, "What a command line needs to sign a person in: the issuer, the audience, the public client and the scopes. No token is needed; not found until the installation's operator has set the client id.")
            .Produces<CliConfigurationResponse>(StatusCodes.Status200OK);
        return endpoints;
    }
}
