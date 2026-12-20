using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Login.Zitadel;

/// <summary>The HTTP implementation of <see cref="IZitadelApi"/> (ZITADEL v4 session API). The bodies carry addresses and codes, so nothing is logged here.</summary>
internal sealed class ZitadelApi(HttpClient http) : IZitadelApi
{
    public async Task<SessionRef?> CreateSessionAsync(string loginName, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["checks"] = new JsonObject { ["user"] = new JsonObject { ["loginName"] = loginName } },
            ["lifetime"] = "900s",
        };
        var result = await SendAsync(HttpMethod.Post, "/v2/sessions", body, cancellationToken);
        return result is { } r && Text(r, "sessionId") is { } id && Text(r, "sessionToken") is { } token ? new SessionRef(id, token) : null;
    }

    public async Task<Challenge?> ChallengeOtpEmailAsync(string sessionId, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["challenges"] = new JsonObject { ["otpEmail"] = new JsonObject { ["returnCode"] = new JsonObject() } } };
        var result = await SendAsync(HttpMethod.Patch, Session(sessionId), body, cancellationToken);
        return result?["challenges"]?["otpEmail"]?.GetValue<string>() is { Length: > 0 } code && Text(result, "sessionToken") is { } token ? new Challenge(code, token) : null;
    }

    public async Task<string?> CheckOtpEmailAsync(string sessionId, string code, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["checks"] = new JsonObject { ["otpEmail"] = new JsonObject { ["code"] = code } } };
        var result = await SendAsync(HttpMethod.Patch, Session(sessionId), body, cancellationToken);
        return result is null ? null : Text(result, "sessionToken");
    }

    public async Task<SessionState?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken)
    {
        var result = await SendAsync(HttpMethod.Get, Session(sessionId) + "?sessionToken=" + Uri.EscapeDataString(sessionToken), null, cancellationToken);
        if (result?["session"] is not JsonObject session)
        {
            return null;
        }

        var factors = session["factors"];
        return new SessionState(
            Text(session, "id") ?? sessionId,
            factors?["user"]?["id"]?.GetValue<string>(),
            Date(factors?["otpEmail"]?["verifiedAt"]),
            Date(factors?["intent"]?["verifiedAt"]),
            Date(session["expirationDate"]));
    }

    public async Task<string?> CreatePersonAsync(string email, CancellationToken cancellationToken)
    {
        var local = email[..email.IndexOf('@', StringComparison.Ordinal)];
        var body = new JsonObject
        {
            ["username"] = email,
            ["profile"] = new JsonObject { ["givenName"] = local, ["familyName"] = local },
            ["email"] = new JsonObject { ["email"] = email, ["isVerified"] = true },
        };
        var created = await SendAsync(HttpMethod.Post, "/v2/users/human", body, cancellationToken);
        if (created is null || Text(created, "userId") is not { } userId)
        {
            return null;
        }

        // The e-mail code must be registered before a code can be asked for.
        return await SendAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(userId) + "/otp_email", new JsonObject(), cancellationToken) is null ? null : userId;
    }

    public async Task<bool> EnsureOtpEmailAsync(string userId, CancellationToken cancellationToken)
    {
        // An existing registration is refused with a 4xx (null) and is fine: the caller asks for a code next and learns whether it works.
        _ = await SendAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(userId) + "/otp_email", new JsonObject(), cancellationToken);
        return true;
    }

    public async Task<string?> FinalizeAuthRequestAsync(string authRequestId, SessionRef session, CancellationToken cancellationToken)
    {
        var result = await SendAsync(HttpMethod.Post, "/v2/oidc/auth_requests/" + Uri.EscapeDataString(authRequestId), SessionBody(session), cancellationToken);
        return result is null ? null : Text(result, "callbackUrl");
    }

    public async Task<DeviceRequest?> GetDeviceRequestAsync(string userCode, CancellationToken cancellationToken)
    {
        var result = await SendAsync(HttpMethod.Get, "/v2/oidc/device_authorization/" + Uri.EscapeDataString(userCode), null, cancellationToken);
        return result?["deviceAuthorizationRequest"] is JsonObject request && Text(request, "id") is { } id ? new DeviceRequest(id, Text(request, "appName") ?? Text(request, "clientId") ?? string.Empty) : null;
    }

    public async Task<bool> ApproveDeviceAsync(string requestId, SessionRef session, CancellationToken cancellationToken)
        => await SendAsync(HttpMethod.Post, "/v2/oidc/device_authorization/" + Uri.EscapeDataString(requestId), SessionBody(session), cancellationToken) is not null;

    public async Task<bool> DenyDeviceAsync(string requestId, CancellationToken cancellationToken)
        => await SendAsync(HttpMethod.Post, "/v2/oidc/device_authorization/" + Uri.EscapeDataString(requestId), new JsonObject { ["deny"] = new JsonObject() }, cancellationToken) is not null;

    private static string Session(string sessionId) => "/v2/sessions/" + Uri.EscapeDataString(sessionId);

    private static JsonObject SessionBody(SessionRef session)
        => new() { ["session"] = new JsonObject { ["sessionId"] = session.SessionId, ["sessionToken"] = session.SessionToken } };

    private static string? Text(JsonNode node, string name) => node[name] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static DateTimeOffset? Date(JsonNode? node)
        => node is JsonValue v && v.TryGetValue<string>(out var text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    // 4xx: the provider refused (null). A network failure or 5xx: it is unavailable (throws), which the page treats as a failed attempt and counts.
    private async Task<JsonObject?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new ZitadelUnavailableException("The identity provider could not be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The client's own timeout: a provider that hangs is "unavailable", not a failure of the page. The caller's cancellation still propagates.
            throw new ZitadelUnavailableException("The identity provider did not answer in time.", exception);
        }

        using (response)
        {
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new ZitadelUnavailableException("The identity provider answered with an error status.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            return string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject;
        }
    }
}
