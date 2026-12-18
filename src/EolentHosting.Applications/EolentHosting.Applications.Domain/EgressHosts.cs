using System;
using System.Collections.Generic;
using System.Linq;

namespace EolentHosting.Applications.Domain;

/// <summary>The list of hosts that a closed application may reach through the egress proxy (egress block plan, decision G3): exact host names in lower case, no wildcard, no port, no address.</summary>
public static class EgressHosts
{
    /// <summary>The most hosts on the list.</summary>
    public const int MaxCount = 200;

    /// <summary>One host in the form the proxy takes, or null when the text is not a plain host name (an address, a wildcard, a port, a path or a space are not).</summary>
    public static string? Normalize(string? text) => HostNames.Normalize(text);

    /// <summary>The host of an absolute <c>https</c> address (a sign-in authority), or null.</summary>
    public static string? HostOf(string? address)
        => Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort ? Normalize(uri.IdnHost) : null;

    /// <summary>Reads a stored list: names separated by a comma, a semicolon, a space or a line break. Names that are not valid are returned apart, so nothing invalid is ever passed on.</summary>
    public static (IReadOnlyList<string> Hosts, IReadOnlyList<string> Invalid) Parse(string? stored)
    {
        var words = (stored ?? string.Empty).Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var valid = new SortedSet<string>(StringComparer.Ordinal);
        var invalid = new List<string>();
        foreach (var word in words)
        {
            if (Normalize(word) is { } host)
            {
                valid.Add(host);
            }
            else
            {
                invalid.Add(word);
            }
        }

        return ([.. valid], invalid);
    }

    /// <summary>The stored form of a list: sorted, one name on a line.</summary>
    public static string Join(IEnumerable<string> hosts) => string.Join('\n', hosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}
