using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.LoginGate;

/// <summary>Reads sessions, people and links from the identity provider with the gate's own read-only key. It logs nothing it reads.</summary>
internal sealed class ZitadelReader(HttpClient http) : ISessionReader
{
    public async Task<SessionFacts?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken)
    {
        var result = await SendAsync(HttpMethod.Get, "/v2/sessions/" + Uri.EscapeDataString(sessionId) + "?sessionToken=" + Uri.EscapeDataString(sessionToken), null, cancellationToken);
        if (result?["session"] is not JsonObject session)
        {
            return null;
        }

        var factors = session["factors"];
        return new SessionFacts(Text(factors?["user"]?["id"]), Date(factors?["otpEmail"]?["verifiedAt"]), Date(factors?["intent"]?["verifiedAt"]), Date(session["expirationDate"]));
    }

    public async Task<PersonFacts?> GetPersonAsync(string userId, string idpId, CancellationToken cancellationToken)
    {
        var user = await SendAsync(HttpMethod.Get, "/v2/users/" + Uri.EscapeDataString(userId), null, cancellationToken);
        if (user?["user"]?["human"] is not JsonObject human)
        {
            return null;
        }

        var links = await SendAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(userId) + "/links/_search", new JsonObject(), cancellationToken);
        // The session does not say which provider its intent came from, so the gate accepts only a person whose one and only link is the company provider: an intent can then come from no other.
        var linked = links?["result"] is JsonArray { Count: > 0 } array && array.All(l => Text(l?["idpId"]) == idpId);
        var verified = human["email"]?["isVerified"] is JsonValue v && v.TryGetValue<bool>(out var isVerified) && isVerified;
        return new PersonFacts(Text(human["email"]?["email"]), linked, verified);
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static DateTimeOffset? Date(JsonNode? node) => Text(node) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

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
            throw new ReaderUnavailableException("The identity provider could not be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ReaderUnavailableException("The identity provider did not answer in time.", exception);
        }

        using (response)
        {
            if ((int)response.StatusCode >= 500)
            {
                throw new ReaderUnavailableException();
            }

            // Anything else that is not a success (not found, permission denied) is "cannot read": the gate refuses.
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
            }
            catch (System.Text.Json.JsonException exception)
            {
                // A body the gate cannot read is "unavailable": it is refused through the gate's own path and counted.
                throw new ReaderUnavailableException("The identity provider answered with something unreadable.", exception);
            }
        }
    }
}
