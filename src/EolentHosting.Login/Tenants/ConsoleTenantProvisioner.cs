using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Tenants;

/// <summary>
/// The Console's tenant of a customer: created through the tenants API with a narrow credential (a machine user whose host role holds the tenant permissions and nothing else), the person's verified address as the first administrator.
/// The id the Console gives is kept as user metadata at the identity provider. Nothing here logs an address, an id of a person or a secret.
/// </summary>
internal sealed partial class ConsoleTenantProvisioner(IHttpClientFactory clients, IOptions<LoginOptions> options, TimeProvider time, ILogger<ConsoleTenantProvisioner> logger) : ITenantProvisioner, IDisposable
{
    internal const string ZitadelClient = "tenants-zitadel";
    internal const string TokenClient = "tenants-token";
    internal const string ConsoleClient = "tenants-console";

    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenUntil;

    public async Task EnsureAsync(string userId, string email, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        try
        {
            if (IsCompany(settings.TenantsCompanyFile, email))
            {
                return;
            }

            if (await ReadMetadataAsync(userId, cancellationToken) is not null)
            {
                return;
            }

            var tenantId = await CreateTenantAsync(userId, email, cancellationToken);
            await WriteMetadataAsync(userId, tenantId, cancellationToken);
            Made(logger);
        }
        catch (HttpRequestException exception)
        {
            throw new TenantUnavailableException("The Console or the identity provider could not be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TenantUnavailableException("The Console or the identity provider did not answer in time.", exception);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A body that is not what it should be, or a credential file that cannot be read: the same "try again", never a 500 and never a token without a tenant.
            throw new TenantUnavailableException("An answer or a credential file was not usable.", exception);
        }
    }

    public void Dispose() => _tokenGate.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "A tenant was made for a new customer.")]
    private static partial void Made(ILogger logger);

    /// <summary>The slug of a customer's tenant: derived from the person's id, so a retry after a failure asks for the same one.</summary>
    internal static string Slug(string userId) => "c-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..12];

    private static bool IsCompany(string file, string email)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return false;
        }

        foreach (var line in File.ReadAllLines(file))
        {
            var entry = line.Trim();
            if (entry.Length > 0 && entry[0] != '#' && string.Equals(entry, email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<string?> ReadMetadataAsync(string userId, CancellationToken cancellationToken)
    {
        var http = clients.CreateClient(ZitadelClient);
        using var response = await http.GetAsync($"/management/v1/users/{Uri.EscapeDataString(userId)}/metadata/{ITenantProvisioner.MetadataKey}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        Require(response);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var value = body?["metadata"]?["value"]?.GetValue<string>();
        return string.IsNullOrEmpty(value) ? null : Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }

    private async Task WriteMetadataAsync(string userId, string tenantId, CancellationToken cancellationToken)
    {
        var http = clients.CreateClient(ZitadelClient);
        var body = new JsonObject { ["value"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(tenantId)) };
        using var response = await http.PostAsJsonAsync($"/management/v1/users/{Uri.EscapeDataString(userId)}/metadata/{ITenantProvisioner.MetadataKey}", body, cancellationToken);
        Require(response);
    }

    private async Task<string> CreateTenantAsync(string userId, string email, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken);
        var http = clients.CreateClient(ConsoleClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenants");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", "signup-" + Slug(userId));
        request.Content = JsonContent.Create(new JsonObject
        {
            ["slug"] = Slug(userId),
            ["name"] = email.Trim(),
            ["administrator"] = new JsonObject { ["email"] = email.Trim() },
        });
        using var response = await http.SendAsync(request, cancellationToken);
        Require(response);
        var created = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        return created?["id"]?.GetValue<string>() is { Length: > 0 } id && Guid.TryParse(id, out _)
            ? id
            : throw new TenantUnavailableException("The Console did not answer with the tenant's id.");
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null && time.GetUtcNow() < _tokenUntil)
            {
                return _token;
            }

            var settings = options.Value;
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = (await File.ReadAllTextAsync(settings.TenantsClientIdFile, cancellationToken)).Trim(),
                ["client_secret"] = (await File.ReadAllTextAsync(settings.TenantsClientSecretFile, cancellationToken)).Trim(),
                ["scope"] = settings.TenantsScope,
            };
            using var response = await clients.CreateClient(TokenClient).PostAsync("/oauth/v2/token", new FormUrlEncodedContent(form), cancellationToken);
            Require(response);
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            _token = body?["access_token"]?.GetValue<string>() ?? throw new TenantUnavailableException("The identity provider gave no token.");
            _tokenUntil = time.GetUtcNow().AddSeconds(Math.Max(30, (body["expires_in"]?.GetValue<int>() ?? 300) - 60));
            return _token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static void Require(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new TenantUnavailableException("A call answered " + (int)response.StatusCode + ".");
        }
    }
}
