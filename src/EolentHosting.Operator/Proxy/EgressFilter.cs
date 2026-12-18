using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Proxy;

/// <summary>
/// The list of hosts that closed applications may reach, made into the filter file of the egress proxy (egress block plan): one exact host name on a line, sorted. Every name is checked before anything is
/// written, so no instruction can write a pattern, a port or a second directive: a wildcard, an uppercase letter, a port, a path, a space, an address or a name with one label is refused.
/// </summary>
public static partial class EgressFilterWriter
{
    /// <summary>The most hosts in a list.</summary>
    public const int MaxHosts = 200;

    /// <summary>The filter file for these hosts.</summary>
    /// <param name="hosts">The exact host names.</param>
    /// <exception cref="ArgumentException">A name is not one the writer may write, a name is there twice, or there are too many. The message names a kind of thing, never the value.</exception>
    public static string Write(IReadOnlyList<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        if (hosts.Count > MaxHosts)
        {
            throw new ArgumentException("The list holds more hosts than the filter takes.", nameof(hosts));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var host in hosts)
        {
            if (host is null || host.Length > 253 || !HostPattern().IsMatch(host))
            {
                throw new ArgumentException("A name on the list is not an exact lower-case host name.", nameof(hosts));
            }

            if (!seen.Add(host))
            {
                throw new ArgumentException("A name is on the list twice.", nameof(hosts));
            }
        }

        var text = new StringBuilder("# The hosts that closed applications may reach. Written by the operator; do not edit.\n");
        foreach (var host in seen.Order(StringComparer.Ordinal))
        {
            text.Append(host).Append('\n');
        }

        return text.ToString();
    }

    // Labels of letters, digits and hyphens (no hyphen at either end), at least two of them, the last one with a letter: not an address, not a wildcard, no port.
    [GeneratedRegex(@"^(?=.*[a-z]\z)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HostPattern();
}

/// <summary>Gives the egress proxy its list.</summary>
public interface IEgressProxy
{
    /// <summary>Replaces the whole list.</summary>
    /// <param name="filter">The filter file.</param>
    /// <param name="cancellationToken">The token.</param>
    /// <exception cref="ProxyException">The list could not be written.</exception>
    Task ApplyAsync(string filter, CancellationToken cancellationToken);
}

/// <summary>
/// Writes the filter file where the egress proxy reads it. The write is atomic (a file beside it is moved over it), so the proxy never reads half a list. The proxy's own container notices the change and
/// reloads (the server setup), because the operator has no access to the container runtime.
/// </summary>
/// <param name="path">The filter file.</param>
public sealed class FileEgressProxy(string path) : IEgressProxy
{
    /// <inheritdoc />
    public async Task ApplyAsync(string filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new ProxyException("The filter file has no folder.");
        var beside = Path.Combine(folder, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(beside, filter, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(beside, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The message of the system may quote a path; the code and the kind are enough.
            throw new ProxyException("The filter file of the egress proxy could not be written (" + exception.GetType().Name + ").");
        }
        finally
        {
            if (File.Exists(beside))
            {
                File.Delete(beside);
            }
        }
    }
}
