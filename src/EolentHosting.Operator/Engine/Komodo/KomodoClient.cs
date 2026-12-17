using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Engine.Komodo;

/// <summary>One line of the log of an update.</summary>
/// <param name="Stage">The stage's name.</param>
/// <param name="Success">Whether it succeeded.</param>
/// <param name="Output">Its output and its error output, one after the other.</param>
public sealed record UpdateLog(string Stage, bool Success, string Output);

/// <summary>How an update of the engine ended.</summary>
/// <param name="Id">The update's id.</param>
/// <param name="Success">Whether it succeeded.</param>
/// <param name="Logs">Its stages.</param>
public sealed record UpdateOutcome(string Id, bool Success, IReadOnlyList<UpdateLog> Logs)
{
    /// <summary>The whole log as text.</summary>
    public string Text => string.Join('\n', Logs.Select(static l => $"[{l.Stage}] {(l.Success ? "ok" : "failed")}\n{l.Output}"));
}

/// <summary>The engine could not be reached, or answered with an error.</summary>
public sealed class KomodoException(string message, Exception? inner = null) : Exception(message, inner)
{
}

/// <summary>
/// The engine's HTTP API, one method for what the adapter needs (<c>docs/plans/komodo-wire.md</c>): <c>POST /&lt;group&gt;/&lt;Request&gt;</c> with the request's fields as the body. It is written from the API's documentation
/// and from the answers of a running engine; no code or client type of the engine is used.
/// </summary>
public sealed class KomodoClient(HttpClient http, TimeProvider time)
{
    /// <summary>How often a running update is asked about.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The name of the header with the key.</summary>
    public const string KeyHeader = "X-Api-Key";

    /// <summary>The name of the header with the secret.</summary>
    public const string SecretHeader = "X-Api-Secret";

    /// <summary>Asks (<c>/read</c>) or changes (<c>/write</c>) and returns the answer.</summary>
    /// <param name="group">The group: <c>read</c>, <c>write</c> or <c>execute</c>.</param>
    /// <param name="request">The request's name.</param>
    /// <param name="body">Its fields.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public async Task<JsonNode?> CallAsync(string group, string request, JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            using var content = JsonContent.Create(body);
            using var response = await http.PostAsync(new Uri($"{group}/{request}", UriKind.Relative), content, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new KomodoException($"The engine refused {request} ({(int)response.StatusCode}): {Truncate(ErrorOf(text))}");
            }

            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (HttpRequestException exception)
        {
            throw new KomodoException($"The engine could not be reached for {request}.", exception);
        }
        catch (JsonException exception)
        {
            throw new KomodoException($"The engine's answer to {request} was not JSON.", exception);
        }
    }

    /// <summary>Starts an execution and returns its update at once, without waiting for the end.</summary>
    /// <param name="request">The request's name.</param>
    /// <param name="body">Its fields.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public async Task<string> StartAsync(string request, JsonObject body, CancellationToken cancellationToken)
    {
        var update = await CallAsync("execute", request, body, cancellationToken).ConfigureAwait(false);
        return update?["_id"]?["$oid"]?.GetValue<string>() ?? throw new KomodoException($"The engine's answer to {request} has no update.");
    }

    /// <summary>Asks about an update until it is complete.</summary>
    /// <param name="id">The update's id.</param>
    /// <param name="limit">The longest wait; <see cref="TimeoutException"/> after it.</param>
    /// <param name="cancellationToken">Stops the wait, not the work.</param>
    public async Task<UpdateOutcome> WaitAsync(string id, TimeSpan limit, CancellationToken cancellationToken)
    {
        var until = time.GetUtcNow() + limit;
        while (true)
        {
            var update = await CallAsync("read", "GetUpdate", new JsonObject { ["id"] = id }, cancellationToken).ConfigureAwait(false);
            if (update?["status"]?.GetValue<string>() == "Complete")
            {
                var logs = (update["logs"] as JsonArray ?? []).Select(static l => new UpdateLog(
                    l?["stage"]?.GetValue<string>() ?? string.Empty,
                    l?["success"]?.GetValue<bool>() ?? false,
                    (l?["stdout"]?.GetValue<string>() ?? string.Empty) + (l?["stderr"]?.GetValue<string>() ?? string.Empty))).ToList();
                return new UpdateOutcome(id, update["success"]?.GetValue<bool>() ?? false, logs);
            }

            if (time.GetUtcNow() >= until)
            {
                throw new TimeoutException($"The engine did not finish {id} in {limit.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} seconds.");
            }

            await Task.Delay(PollInterval, time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Starts an execution and waits for its end.</summary>
    /// <param name="request">The request's name.</param>
    /// <param name="body">Its fields.</param>
    /// <param name="limit">The longest wait.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    public async Task<UpdateOutcome> RunAsync(string request, JsonObject body, TimeSpan limit, CancellationToken cancellationToken)
        => await WaitAsync(await StartAsync(request, body, cancellationToken).ConfigureAwait(false), limit, cancellationToken).ConfigureAwait(false);

    private static string ErrorOf(string text)
    {
        try
        {
            return JsonNode.Parse(text)?["error"]?.GetValue<string>() ?? text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];
}
