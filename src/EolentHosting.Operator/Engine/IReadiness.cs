using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Engine;

/// <summary>Asks an application whether it is ready (PRD, D5): the host's <c>/health/ready</c>, not the engine's or the container's own word, which are green for a host that cannot serve (the trial).</summary>
public interface IReadiness
{
    /// <summary>Whether the application answers that it is ready. Not reachable is not ready.</summary>
    /// <param name="application">The short name.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<bool> IsReadyAsync(string application, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IReadiness"/> over HTTP: the address is a template with <c>{application}</c> in it, set by the operator's own configuration because where the operator runs decides how an application's container can be reached.
/// </summary>
public sealed class HttpReadiness(HttpClient http, string template) : IReadiness
{
    /// <inheritdoc/>
    public async Task<bool> IsReadyAsync(string application, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(application);
        try
        {
            using var response = await http.GetAsync(new Uri(template.Replace("{application}", application, StringComparison.Ordinal)), cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
