using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;

namespace EolentHosting.Operator.Link;

/// <summary>The Console cannot be reached, or answered that it has a problem of its own: the call is repeated later (PRD, T13).</summary>
public sealed class ConsoleUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ConsoleUnavailableException()
        : this("The Console is not available.")
    {
    }

    /// <summary>Creates the exception with a text.</summary>
    /// <param name="message">What happened; never a body or a value.</param>
    public ConsoleUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with its reason.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The reason.</param>
    public ConsoleUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The Console refused a call, and repeating it will not change that (a task that is lost, a wrong credential).</summary>
public sealed class ConsoleRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ConsoleRefusedException()
        : this(HttpStatusCode.BadRequest)
    {
    }

    /// <summary>Creates the exception for a status.</summary>
    /// <param name="status">The answer.</param>
    public ConsoleRefusedException(HttpStatusCode status)
        : base($"The Console refused the call: {(int)status}.") => Status = status;

    /// <summary>Creates the exception for a status, with its reason.</summary>
    /// <param name="status">The answer.</param>
    /// <param name="innerException">The reason.</param>
    public ConsoleRefusedException(HttpStatusCode status, Exception innerException)
        : base($"The Console refused the call: {(int)status}.", innerException) => Status = status;

    /// <summary>The answer.</summary>
    public HttpStatusCode Status { get; }
}

/// <summary>The source of a build, with the response that carries it. Disposing releases both.</summary>
public sealed class SourceDownload : IDisposable
{
    private readonly HttpResponseMessage _response;

    internal SourceDownload(HttpResponseMessage response, System.IO.Stream content, string? sha256)
    {
        _response = response;
        Content = content;
        Sha256 = sha256;
    }

    /// <summary>The archive.</summary>
    public System.IO.Stream Content { get; }

    /// <summary>The checksum the Console sent with it; the one that counts is that of the instructions.</summary>
    public string? Sha256 { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        Content.Dispose();
        _response.Dispose();
    }
}

/// <summary>
/// The operator's calls to the Console (PRD, T4 to T12). The <see cref="HttpClient"/> carries the credential in its default headers and has the Console's address; nothing here prints a body, a header or a value.
/// </summary>
public sealed class ConsoleClient(HttpClient http)
{
    /// <summary>The header with the claim token (T11).</summary>
    public const string ClaimTokenHeader = "X-Claim-Token";

    /// <summary>The header with the credential (T7).</summary>
    public const string CredentialHeader = "X-Operator-Credential";

    /// <summary>The header with the checksum of the archive (T11).</summary>
    public const string ChecksumHeader = "X-Content-Sha256";

    private const string Root = "/internal/v1/operator";

    /// <summary>How long a small call (claim, heartbeat, result, report) may take. The client's own time limit is for the download of a source; a Console that accepts the connection and does not answer must not stop a heartbeat for that long.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(20);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Asks for work; null when there is none.</summary>
    public async Task<ClaimedTask?> ClaimAsync(string server, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(Root + "/tasks/claim", new ClaimRequest(server), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        return await ReadAsync<ClaimedTask>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Says that the task goes on, and learns whether it is to stop (T5).</summary>
    public async Task<TaskHeartbeatAnswer> HeartbeatAsync(Guid taskId, TaskHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        using var response = await PostAsync($"{Root}/tasks/{taskId}/heartbeat", heartbeat, cancellationToken).ConfigureAwait(false);
        return await ReadAsync<TaskHeartbeatAnswer>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Says how the task ended. The same report again is accepted by the Console.</summary>
    public async Task ReportResultAsync(Guid taskId, TaskReport report, CancellationToken cancellationToken)
    {
        using var response = await PostAsync($"{Root}/tasks/{taskId}/result", report, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Says what runs (T10).</summary>
    public async Task<ServerReportAnswer> ReportAsync(ServerReportRequest report, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(Root + "/report", report, cancellationToken).ConfigureAwait(false);
        return await ReadAsync<ServerReportAnswer>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches the source of a build; null when the Console does not give it (T11). The whole download, body included, is bound by the client's own time limit (30 minutes in the process), which is far above what an upload of at most the Console's size needs.</summary>
    public async Task<SourceDownload?> OpenSourceAsync(Guid taskId, Guid claimToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{Root}/tasks/{taskId}/source", UriKind.Relative));
        request.Headers.Add(ClaimTokenHeader, claimToken.ToString());
        var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return null;
        }

        var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return new SourceDownload(response, content, response.Headers.TryGetValues(ChecksumHeader, out var values) ? values.FirstOrDefault() : null);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body, body.GetType(), options: Options) };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CallTimeout);
        return await SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token, cancellationToken).ConfigureAwait(false) ?? throw new ConsoleRefusedException(HttpStatusCode.NotFound);
    }

    // Null only for 404 of the source, which is an answer and not a failure.
    private async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken cancellationToken, CancellationToken? stop = null)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ConsoleUnavailableException("The Console cannot be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!(stop ?? cancellationToken).IsCancellationRequested)
        {
            throw new ConsoleUnavailableException("The Console did not answer in time.", exception);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        if (status == HttpStatusCode.NotFound && request.Method == HttpMethod.Get)
        {
            return null;
        }

        // The Console's own trouble, and what asks to wait, is repeated; the rest is final.
        throw status is >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            ? new ConsoleUnavailableException($"The Console answered {(int)status}.")
            : new ConsoleRefusedException(status);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Options, cancellationToken).ConfigureAwait(false) ?? throw new ConsoleUnavailableException("The Console's answer is empty.");
        }
        catch (JsonException exception)
        {
            throw new ConsoleUnavailableException("The Console's answer is not what was expected.", exception);
        }
    }
}
