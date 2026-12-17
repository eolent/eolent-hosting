using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;

namespace EolentHosting.Operator.Proxy;

/// <summary>Looks whether an own domain leads to this server (N3).</summary>
public interface IDomainChecker
{
    /// <summary>One answer per host asked for.</summary>
    /// <param name="instructions">The hosts.</param>
    /// <param name="cancellationToken">The token.</param>
    Task<DomainCheckResult> CheckAsync(DomainCheckInstructions instructions, CancellationToken cancellationToken);
}

/// <summary>A host leads here when one of its A or AAAA records is one of this server's own addresses (<c>OPERATOR_SERVER_ADDRESSES</c>).</summary>
/// <param name="serverAddresses">The addresses of this server as the world sees them.</param>
/// <param name="resolve">The resolver; the system's by default.</param>
public sealed class DnsDomainChecker(IReadOnlyList<IPAddress> serverAddresses, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) : IDomainChecker
{
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve = resolve ?? SystemResolver;

    private static Task<IPAddress[]> SystemResolver(string host, CancellationToken token) => Dns.GetHostAddressesAsync(host, token);

    /// <inheritdoc/>
    public async Task<DomainCheckResult> CheckAsync(DomainCheckInstructions instructions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        if (serverAddresses.Count == 0)
        {
            throw new InvalidOperationException("The operator has no address of this server to compare a domain with.");
        }

        var answers = new List<DomainChecked>();
        var expected = string.Join(", ", serverAddresses.Select(static a => (a.AddressFamily == AddressFamily.InterNetworkV6 ? "AAAA " : "A ") + a));
        foreach (var host in instructions.Hosts)
        {
            IPAddress[] found;
            try
            {
                found = await _resolve(host, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException or IOException)
            {
                answers.Add(new DomainChecked(host, false, $"The name does not resolve yet. Set the record: {expected}."));
                continue;
            }

            answers.Add(found.Any(a => serverAddresses.Contains(a))
                ? new DomainChecked(host, true, null)
                : new DomainChecked(host, false, $"The name resolves to {string.Join(", ", found.Select(static a => a.ToString()).Order(StringComparer.Ordinal))}. Set the record: {expected}."));
        }

        return new DomainCheckResult(answers);
    }
}
