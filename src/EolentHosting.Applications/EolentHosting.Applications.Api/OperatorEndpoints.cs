using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Applications.Api;

/// <summary>
/// The internal API (T4 to T8): the operator asks for work and reports. It is outside <c>/api</c>, so the proxy does not route it, and it is not in the API description. Without a configured credential it is not
/// mapped at all.
/// </summary>
public static class OperatorEndpoints
{
    /// <summary>The configuration value with the credential both processes know; the environment variable is <c>Applications__OperatorCredential</c>.</summary>
    public const string CredentialKey = "Applications:OperatorCredential";

    /// <summary>The header that carries it. Not <c>Authorization</c>, which belongs to the tokens of people.</summary>
    public const string CredentialHeader = "X-Operator-Credential";

    /// <summary>The header with the task's claim token, for the source of a build (T11). Never in the address, where it would be logged.</summary>
    public const string ClaimTokenHeader = "X-Claim-Token";

    /// <summary>The header with the checksum of the archive (T11).</summary>
    public const string ChecksumHeader = "X-Content-Sha256";

    /// <summary>The shortest credential (T7).</summary>
    public const int MinCredentialLength = 32;

    /// <summary>Where the API is.</summary>
    public const string Root = "/internal/v1/operator";

    private const long MaxBodyBytes = 1024 * 1024;

    /// <summary>Maps the internal API if a credential is configured.</summary>
    /// <exception cref="InvalidOperationException">The credential is too short.</exception>
    public static IEndpointRouteBuilder MapOperatorApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var credential = endpoints.ServiceProvider.GetRequiredService<IConfiguration>()[CredentialKey];
        if (string.IsNullOrEmpty(credential))
        {
            return endpoints;
        }

        if (credential.Length < MinCredentialLength)
        {
            throw new InvalidOperationException($"{CredentialKey} must have at least {MinCredentialLength} characters. Make one with: openssl rand -hex 32");
        }

        // From here on the operator can reach this process.
        _ = endpoints.ServiceProvider.GetRequiredService<WatchStart>();
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(credential));
        Map("POST", "/tasks/claim", static async (context, dispatcher) =>
        {
            var server = (await context.ReadBodyAsync<ClaimRequest>().ConfigureAwait(false)).Server;
            if (string.IsNullOrEmpty(server))
            {
                throw new EolentValidationException([ValidationItem.Required("/server")]);
            }

            // If the operator hangs up now, the claim is saved whole or not at all; one that it never heard of ends as lost.
            return await dispatcher.ClaimAsync(server, context.RequestAborted).ConfigureAwait(false) is { } task ? Results.Json(task) : Results.NoContent();
        });
        Map("POST", "/tasks/{taskId}/heartbeat", static async (context, dispatcher) =>
            Results.Json(await dispatcher.HeartbeatAsync(TaskId(context), await context.ReadBodyAsync<TaskHeartbeat>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false)));
        Map("POST", "/report", static async (context, dispatcher) =>
            Results.Json(new ServerReportAnswer(await dispatcher.ReportAsync(await context.ReadBodyAsync<ServerReportRequest>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false))));
        Map("GET", "/tasks/{taskId}/source", static async (context, dispatcher) =>
        {
            // Everything that is not a running build of this claim looks the same (T11).
            if (!Guid.TryParse(context.Request.Headers[ClaimTokenHeader].ToString(), out var token) || !Guid.TryParse((string?)context.Request.RouteValues["taskId"], out var id))
            {
                throw EolentException.NotFound();
            }

            var source = await dispatcher.OpenSourceAsync(id, token, context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
            context.Response.Headers[ChecksumHeader] = source.Sha256;
            return Results.Stream(source.Content, "application/gzip");
        });
        Map("POST", "/tasks/{taskId}/result", static async (context, dispatcher) =>
        {
            await dispatcher.ReportAsync(TaskId(context), await context.ReadBodyAsync<TaskReport>().ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false);
            return Results.NoContent();
        });
        return endpoints;

        void Map(string method, string pattern, Func<HttpContext, IOperatorDispatcher, Task<IResult>> handler) => endpoints
            .MapMethods(Root + pattern, [method], async (HttpContext context) =>
            {
                // Hashed first, so that the comparison says nothing about the length either.
                var given = SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Headers[CredentialHeader].ToString()));
                if (!CryptographicOperations.FixedTimeEquals(given, expected))
                {
                    throw EolentException.Unauthenticated();
                }

                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                {
                    size.MaxRequestBodySize = MaxBodyBytes;
                }

                // The answer to a claim holds secrets.
                context.Response.Headers.CacheControl = "no-store";
                return await handler(context, context.RequestServices.GetRequiredService<IOperatorDispatcher>()).ConfigureAwait(false);
            })
            .WithMetadata(new EolentTenancyAttribute(Tenancy.None))
            .ExcludeFromDescription();
    }

    private static Guid TaskId(HttpContext context) => Requests.ParseId((string)context.Request.RouteValues["taskId"]!);
}
