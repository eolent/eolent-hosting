using System;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Proxy;

/// <summary>Gives the proxy its configuration.</summary>
public interface IProxy
{
    /// <summary>Replaces the whole configuration. The proxy checks it first: a refused one changes nothing there.</summary>
    /// <param name="caddyfile">The configuration.</param>
    /// <param name="cancellationToken">The token.</param>
    /// <exception cref="ProxyException">The proxy refused it or could not be reached.</exception>
    Task ApplyAsync(string caddyfile, CancellationToken cancellationToken);
}

/// <summary>The proxy did not take the configuration.</summary>
public sealed class ProxyException : Exception
{
    /// <summary>The code of the failure.</summary>
    public const string Code = "Operator.Proxy.Failed";

    /// <summary>Creates the exception.</summary>
    public ProxyException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What the proxy said.</param>
    public ProxyException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">Why.</param>
    public ProxyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Caddy's admin API, over the unix socket that the proxy's own configuration names (<c>POST /load</c> with a Caddyfile).</summary>
public sealed class CaddyAdmin : IProxy, IDisposable
{
    private readonly HttpClient _http;

    /// <summary>Creates the client.</summary>
    /// <param name="socketPath">The socket file.</param>
    public CaddyAdmin(string socketPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        _http = new HttpClient(handler, disposeHandler: true) { BaseAddress = new Uri("http://caddy-admin/"), Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <inheritdoc/>
    public async Task ApplyAsync(string caddyfile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caddyfile);
        try
        {
            using var content = new StringContent(caddyfile, Encoding.UTF8, "text/caddyfile");
            using var response = await _http.PostAsync(new Uri("load", UriKind.Relative), content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var said = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new ProxyException($"The proxy refused the configuration ({(int)response.StatusCode}): {(said.Length > 600 ? said[..600] : said)}");
            }
        }
        catch (HttpRequestException exception)
        {
            throw new ProxyException("The proxy could not be reached through its admin socket.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The client's own timeout, not a stop of the operator: it is the proxy that did not answer.
            throw new ProxyException("The proxy did not answer through its admin socket in time.", exception);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();
}
