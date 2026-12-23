using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Application;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>Where and how the Console reaches the identity provider to make clients (plan HOSTING-APP-SIGN-IN-PLAN, AD4). Bound from the <c>SignInClients</c> section; with no <see cref="Url"/> the sign-in mode Hosted is not available.</summary>
public sealed class SignInClientsOptions
{
    /// <summary>The section's name.</summary>
    public const string Section = "SignInClients";

    /// <summary>The identity provider's API on the internal network.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The host name the instance answers to (sent as <c>x-zitadel-instance-host</c>); empty when <see cref="Url"/> is the instance's own address.</summary>
    public string InstanceHost { get; set; } = string.Empty;

    /// <summary>The dedicated organisation that holds the projects of the customers' applications.</summary>
    public string OrganizationId { get; set; } = string.Empty;

    /// <summary>The file with the machine user's client id (the narrow credential, <c>ORG_OWNER</c> of that organisation and nothing else).</summary>
    public string ClientIdFile { get; set; } = string.Empty;

    /// <summary>The file with its client secret.</summary>
    public string ClientSecretFile { get; set; } = string.Empty;

    /// <summary>The issuer's address that the tokens carry (the <c>AUTHENTICATION_AUTHORITY</c> of a hosted application).</summary>
    public string Authority { get; set; } = string.Empty;
}

/// <summary>The sign-in clients at ZITADEL (management API v1), made in the one dedicated organisation. Nothing here logs or returns a secret.</summary>
public sealed class ZitadelSignInClients(HttpClient http, SignInClientsOptions options, TimeProvider time) : ISignInClients, IDisposable
{
    /// <summary>The name of the web client in every project.</summary>
    public const string ClientName = "web";

    private const string ApiScope = "openid urn:zitadel:iam:org:project:id:zitadel:aud";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenUntil;

    /// <inheritdoc />
    public bool IsAvailable => !string.IsNullOrEmpty(options.Url) && !string.IsNullOrEmpty(options.OrganizationId) && !string.IsNullOrEmpty(options.ClientIdFile) && !string.IsNullOrEmpty(options.Authority);

    /// <inheritdoc />
    public string Authority => options.Authority;

    /// <summary>The name of the project of an application.</summary>
    public static string ProjectName(Guid applicationId) => "app-" + applicationId.ToString("D");

    /// <inheritdoc />
    public async Task<SignInClient> EnsureAsync(Guid applicationId, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var name = ProjectName(applicationId);
        var found = await SendAsync(HttpMethod.Post, "/management/v1/projects/_search", new JsonObject
        {
            ["queries"] = new JsonArray(new JsonObject { ["nameQuery"] = new JsonObject { ["name"] = name, ["method"] = "TEXT_QUERY_METHOD_EQUALS" } }),
        }, cancellationToken).ConfigureAwait(false);
        var projectId = found?["result"]?.AsArray().FirstOrDefault()?["id"]?.GetValue<string>();
        projectId ??= (await SendAsync(HttpMethod.Post, "/management/v1/projects", new JsonObject
        {
            ["name"] = name,
            ["projectRoleAssertion"] = false,
            ["projectRoleCheck"] = false,
            ["hasProjectCheck"] = false,
        }, cancellationToken).ConfigureAwait(false))?["id"]?.GetValue<string>();
        if (string.IsNullOrEmpty(projectId))
        {
            throw new InvalidOperationException("The identity provider gave no project id.");
        }

        var clientId = await FindClientIdAsync(projectId, cancellationToken).ConfigureAwait(false);
        clientId ??= (await SendAsync(HttpMethod.Post, $"/management/v1/projects/{projectId}/apps/oidc", ClientBody(ClientName, hosts), cancellationToken).ConfigureAwait(false))?["clientId"]?.GetValue<string>();
        return string.IsNullOrEmpty(clientId) ? throw new InvalidOperationException("The identity provider gave no client id.") : new SignInClient(projectId, clientId);
    }

    /// <inheritdoc />
    public async Task<SignInClientState?> GetAsync(SignInClient client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        var app = await FindAppAsync(client.ProjectId, client.ClientId, cancellationToken).ConfigureAwait(false);
        if (app is null)
        {
            return null;
        }

        var config = app["oidcConfig"];
        return new SignInClientState(Strings(config?["redirectUris"]), Strings(config?["postLogoutRedirectUris"]), Strings(config?["grantTypes"]));
    }

    /// <inheritdoc />
    public async Task SetAddressesAsync(SignInClient client, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hosts);
        var app = await FindAppAsync(client.ProjectId, client.ClientId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The client is not at the identity provider.");
        var id = app["id"]?.GetValue<string>() ?? throw new InvalidOperationException("The identity provider gave no application id.");
        var body = ClientBody(null, hosts);
        _ = await SendAsync(HttpMethod.Put, $"/management/v1/projects/{client.ProjectId}/apps/{id}/oidc_config", body, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string projectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        using var request = await NewAsync(HttpMethod.Delete, $"/management/v1/projects/{Uri.EscapeDataString(projectId)}", null, cancellationToken).ConfigureAwait(false);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        // A project that is not there is as good as deleted: the provider says 404, or 400 with "not found" for an id it knows nothing of.
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound || (response.StatusCode == HttpStatusCode.BadRequest && text.Contains("not found", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        throw new HttpRequestException("Deleting a project answered " + (int)response.StatusCode + ".");
    }

    /// <inheritdoc />
    public async Task<SignInOrganisation> InspectAsync(CancellationToken cancellationToken)
    {
        var projects = await SendAsync(HttpMethod.Post, "/management/v1/projects/_search", new JsonObject { ["query"] = new JsonObject { ["limit"] = 1000 } }, cancellationToken).ConfigureAwait(false);
        var members = await SendAsync(HttpMethod.Post, "/management/v1/orgs/me/members/_search", new JsonObject { ["query"] = new JsonObject { ["limit"] = 1000 } }, cancellationToken).ConfigureAwait(false);
        var users = await SendAsync(HttpMethod.Post, "/management/v1/users/_search", new JsonObject { ["query"] = new JsonObject { ["limit"] = 1000 } }, cancellationToken).ConfigureAwait(false);
        return new SignInOrganisation(
            [.. (projects?["result"]?.AsArray() ?? []).Select(static p => (p?["id"]?.GetValue<string>() ?? string.Empty, p?["name"]?.GetValue<string>() ?? string.Empty))],
            [.. (members?["result"]?.AsArray() ?? []).Select(static m => m?["userId"]?.GetValue<string>() ?? string.Empty)],
            [.. (users?["result"]?.AsArray() ?? []).Select(static u => u?["userName"]?.GetValue<string>() ?? string.Empty)]);
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>The body of a web client: public, code flow with PKCE, refresh tokens, JWT access tokens, and exactly the addresses of the hosts.</summary>
    internal static JsonObject ClientBody(string? name, IReadOnlyList<string> hosts)
    {
        var body = new JsonObject
        {
            ["redirectUris"] = new JsonArray([.. hosts.Select(static h => (JsonNode)SignInAddresses.Redirect(h))]),
            ["postLogoutRedirectUris"] = new JsonArray([.. hosts.Select(static h => (JsonNode)SignInAddresses.PostLogout(h))]),
            ["responseTypes"] = new JsonArray("OIDC_RESPONSE_TYPE_CODE"),
            ["grantTypes"] = new JsonArray("OIDC_GRANT_TYPE_AUTHORIZATION_CODE", "OIDC_GRANT_TYPE_REFRESH_TOKEN"),
            ["appType"] = "OIDC_APP_TYPE_USER_AGENT",
            ["authMethodType"] = "OIDC_AUTH_METHOD_TYPE_NONE",
            ["accessTokenType"] = "OIDC_TOKEN_TYPE_JWT",
            ["idTokenUserinfoAssertion"] = true,
        };
        if (name is not null)
        {
            body["name"] = name;
        }

        return body;
    }

    private static List<string> Strings(JsonNode? node) => [.. (node?.AsArray() ?? []).Select(static n => n?.GetValue<string>() ?? string.Empty)];

    private async Task<JsonNode?> FindAppAsync(string projectId, string clientId, CancellationToken cancellationToken)
    {
        var apps = await SendAsync(HttpMethod.Post, $"/management/v1/projects/{Uri.EscapeDataString(projectId)}/apps/_search", new JsonObject(), cancellationToken, allowNotFound: true).ConfigureAwait(false);
        return apps?["result"]?.AsArray().FirstOrDefault(a => a?["oidcConfig"]?["clientId"]?.GetValue<string>() == clientId);
    }

    private async Task<string?> FindClientIdAsync(string projectId, CancellationToken cancellationToken)
    {
        var apps = await SendAsync(HttpMethod.Post, $"/management/v1/projects/{Uri.EscapeDataString(projectId)}/apps/_search", new JsonObject(), cancellationToken).ConfigureAwait(false);
        return apps?["result"]?.AsArray().FirstOrDefault(static a => a?["name"]?.GetValue<string>() == ClientName)?["oidcConfig"]?["clientId"]?.GetValue<string>();
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken, bool allowNotFound = false)
    {
        using var request = await NewAsync(method, path, body, cancellationToken).ConfigureAwait(false);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        // Only the status goes into the exception: an answer can hold ids and names that do not belong in a log.
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken).ConfigureAwait(false)
            : throw new HttpRequestException($"The identity provider answered {(int)response.StatusCode} to {method} {path.Split('?')[0]}.");
    }

    private async Task<HttpRequestMessage> NewAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(cancellationToken).ConfigureAwait(false));
        request.Headers.Add("x-zitadel-orgid", options.OrganizationId);
        if (!string.IsNullOrEmpty(options.InstanceHost))
        {
            request.Headers.Add("x-zitadel-instance-host", options.InstanceHost);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_token is not null && time.GetUtcNow() < _tokenUntil)
            {
                return _token;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/v2/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = (await File.ReadAllTextAsync(options.ClientIdFile, cancellationToken).ConfigureAwait(false)).Trim(),
                    ["client_secret"] = (await File.ReadAllTextAsync(options.ClientSecretFile, cancellationToken).ConfigureAwait(false)).Trim(),
                    ["scope"] = ApiScope,
                }),
            };
            if (!string.IsNullOrEmpty(options.InstanceHost))
            {
                request.Headers.Add("x-zitadel-instance-host", options.InstanceHost);
            }

            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"The identity provider's token endpoint answered {(int)response.StatusCode}.");
            }

            var body = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken).ConfigureAwait(false);
            _token = body?["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException("The identity provider gave no token.");
            _tokenUntil = time.GetUtcNow().AddSeconds(Math.Max(30, (body["expires_in"]?.GetValue<int>() ?? 300) - 60));
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }
}
