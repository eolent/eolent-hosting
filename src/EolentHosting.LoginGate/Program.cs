using System;
using System.IO;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using EolentHosting.LoginGate;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

// The approval gate: the second lock of the sign-in (docs/login.md). A process of its own, with its own read-only key, so a fault in the login page cannot reach it.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGate(builder.Configuration);
var app = builder.Build();
app.MapGate();
await app.RunAsync();

namespace EolentHosting.LoginGate
{
    /// <summary>The wiring of the gate, shared by the program and the tests.</summary>
    public static class GateWiring
    {
        /// <summary>Adds the gate's services.</summary>
        public static IServiceCollection AddGate(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddOptions<GateOptions>().Bind(configuration.GetSection("Gate"));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<ApprovalGate>();
            services.AddHttpClient<ISessionReader, ZitadelReader>((provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<GateOptions>>().Value;
                http.BaseAddress = Uri.TryCreate(options.ZitadelUrl, UriKind.Absolute, out var url) ? url : throw new InvalidOperationException("Set Gate:ZitadelUrl to the address of the identity provider's API.");
                http.Timeout = TimeSpan.FromSeconds(5);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Secret(options.ReaderKey, options.ReaderKeyFile, "Gate:ReaderKey"));
                if (!string.IsNullOrEmpty(options.ZitadelInstanceHost))
                {
                    http.DefaultRequestHeaders.Add("x-zitadel-instance-host", options.ZitadelInstanceHost);
                }
            });
            return services;
        }

        /// <summary>Maps the gate's routes.</summary>
        public static void MapGate(this WebApplication app)
        {
            app.MapGet("/healthz", () => Results.Text("ok"));
            app.MapGet("/metrics", (HttpContext http, ApprovalGate gate, IOptions<GateOptions> options)
                => options.Value.MetricsPort != 0 && http.Connection.LocalPort != options.Value.MetricsPort ? Results.NotFound() : Results.Text(gate.Render(), "text/plain; version=0.0.4"));

            // The request target on the approval calls. It answers the request unchanged to allow, and 403 to interrupt the call.
            app.MapPost("/gate/approval", async (HttpContext http, ApprovalGate gate, IOptions<GateOptions> options) =>
            {
                var o = options.Value;
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
                {
                    // The cap is enforced while reading: a larger body is never buffered.
                    if (buffer.Length + read > 256 * 1024)
                    {
                        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                    }

                    buffer.Write(chunk, 0, read);
                }

                // The signature first: nothing is read from the provider for a call that is not its own.
                var key = Secret(o.SigningKey, o.SigningKeyFile, "Gate:SigningKey");
                if (!SignatureVerifier.IsValid(http.Request.Headers["Zitadel-Signature"].ToString(), buffer.ToArray(), key, app.Services.GetRequiredService<TimeProvider>().GetUtcNow(), o.SignatureTolerance))
                {
                    return Results.StatusCode(StatusCodes.Status401Unauthorized);
                }

                JsonNode? payload;
                try
                {
                    payload = JsonNode.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
                }
                catch (System.Text.Json.JsonException)
                {
                    return Results.StatusCode(StatusCodes.Status400BadRequest);
                }

                var request = (payload as JsonObject)?["request"];
                var decision = await gate.DecideAsync(request, http.RequestAborted);
                return decision.Allowed
                    ? Results.Content((request ?? new JsonObject()).ToJsonString(), "application/json")
                    : Results.Json(new JsonObject { ["forwardedStatusCode"] = 403, ["forwardedErrorMessage"] = "no confirmed sign-in" }, statusCode: StatusCodes.Status403Forbidden);
            });
        }

        private static string Secret(string value, string file, string name)
        {
            var key = !string.IsNullOrWhiteSpace(value) ? value : !string.IsNullOrWhiteSpace(file) ? File.ReadAllText(file) : string.Empty;
            return string.IsNullOrWhiteSpace(key) ? throw new InvalidOperationException($"Set {name} or {name}File.") : key.Trim();
        }
    }
}
