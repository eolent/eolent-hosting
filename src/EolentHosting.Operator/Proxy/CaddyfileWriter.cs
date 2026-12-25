using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Proxy;

/// <summary>Where the Console itself is served by the proxy: its host name and the address of its web container inside the applications' network.</summary>
/// <param name="Host">The Console's host name.</param>
/// <param name="Upstream">Where the proxy reaches it, <c>name:port</c>.</param>
public sealed record ConsoleRoute(string Host, string Upstream);

/// <summary>The wildcard certificate of the applications' addresses (DNS-01 by delegation): the hosts exactly one label below <paramref name="Root"/> are served by one site block with one certificate for <c>*.Root</c>.</summary>
/// <param name="Root">The domain below which the applications have their addresses.</param>
/// <param name="ChallengeDomain">The full name the proxy writes the challenge record at (the target of the delegating CNAME), for example <c>_acme-challenge.</c> and a name in a zone the proxy's DNS module can edit.</param>
/// <param name="AuthorityDirectory">The certificate authority's directory address when it is not the production one (the test environment), or null.</param>
public sealed record WildcardSettings(string Root, string ChallengeDomain, string? AuthorityDirectory);

/// <summary>The table of addresses made into the proxy's configuration. Every name that gets into the text is checked first, so no instruction can write a directive of its own (the same rule as the renderer's, F2).</summary>
public static partial class CaddyfileWriter
{
    /// <summary>The port of both containers of an application (F6).</summary>
    public const int ApplicationPort = 8080;

    /// <summary>The Caddyfile for these routes. The Console's own address is always in it, so that a table without applications does not take the Console off the proxy.</summary>
    /// <param name="routes">The routes.</param>
    /// <param name="console">The Console's route, which is always in the file: the admin API replaces the whole configuration, so a file without it would take the Console off the proxy.</param>
    /// <param name="socketPath">Where the proxy's admin API listens: it is a file, so that only who may open the file can change the proxy.</param>
    /// <param name="acmeEmail">The address for the certificate authority's notices, or null.</param>
    /// <param name="wildcard">The wildcard certificate of the applications' addresses, or null for one certificate per address (the output is then exactly what it was before the wildcard existed).</param>
    /// <exception cref="ArgumentException">A name is not one the writer may write.</exception>
    public static string Write(IReadOnlyList<RouteInstruction> routes, ConsoleRoute console, string socketPath, string? acmeEmail, WildcardSettings? wildcard = null)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(console);
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        if (socketPath.Any(static c => c is < '!' or '\u007f' or '{' or '}' or '"' or '\\' or '|'))
        {
            throw new ArgumentException("The path of the admin socket holds a character that is not written.", nameof(socketPath));
        }

        if (acmeEmail is not null && !EmailPattern().IsMatch(acmeEmail))
        {
            throw new ArgumentException("The address for the certificate authority is not an e-mail address.", nameof(acmeEmail));
        }

        if (wildcard is not null)
        {
            CheckWildcard(wildcard);
        }

        var text = new StringBuilder();
        text.Append("{\n\tadmin unix/").Append(socketPath).Append("|0666\n");
        if (acmeEmail is not null)
        {
            text.Append("\temail ").Append(acmeEmail).Append('\n');
        }

        text.Append("}\n");
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        Check(HostPattern().IsMatch(console.Host), "the Console's host name");
        Check(UpstreamPattern().IsMatch(console.Upstream), "the Console's upstream");
        _ = hosts.Add(console.Host);
        text.Append('\n').Append(console.Host).Append(" {\n\tencode zstd gzip\n\treverse_proxy ").Append(console.Upstream).Append("\n}\n");
        var served = routes.Where(static r => r.RedirectTo is null).Select(static r => r.Host).ToHashSet(StringComparer.Ordinal);

        var wildcardRoutes = new List<RouteInstruction>();
        foreach (var route in routes.OrderBy(static r => r.Host, StringComparer.Ordinal))
        {
            Check(HostPattern().IsMatch(route.Host), "a host name");
            Check(Names.IsApplication(route.Application), "an application's short name");
            Check(route.Upstream is "host" or "web", "an upstream");
            Check(route.RedirectTo is null || HostPattern().IsMatch(route.RedirectTo), "the host that is redirected to");
            Check(hosts.Add(route.Host), "a host name that is served twice");
            Check(route.RedirectTo is null || served.Contains(route.RedirectTo), "a redirect to a host that is not served by an application (a chain, or none)");
            if (wildcard is not null && IsOneLabelBelow(route.Host, wildcard.Root))
            {
                wildcardRoutes.Add(route);
                continue;
            }

            text.Append('\n').Append(route.Host).Append(" {\n");
            if (route.RedirectTo is { } primary)
            {
                // The others redirect to the primary address, keeping the path and the query (N5).
                text.Append("\tredir https://").Append(primary).Append("{uri} permanent\n");
            }
            else
            {
                text.Append("\tencode zstd gzip\n\treverse_proxy ").Append(route.Application).Append('-').Append(route.Upstream).Append(':').Append(ApplicationPort.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            text.Append("}\n");
        }

        if (wildcard is not null)
        {
            WriteWildcard(text, wildcard, wildcardRoutes);
        }

        // Fixed sites of the installation (a file each, put there by its setup, for example an identity provider's address) survive the operator's rewrite of the whole configuration. Checked with Caddy 2.10: a glob that matches nothing, or a missing folder, is only a warning and the configuration is valid. A fixed site must not use a host name that the Console or an application serves: Caddy would refuse the file for two site blocks of one address.
        text.Append("\nimport /etc/caddy/static/*.caddy\n");
        return text.ToString();
    }

    /// <summary>Checks the wildcard settings the way <see cref="Write"/> does, so that a mistake in them can be found when the operator starts and not at the first address task.</summary>
    /// <param name="wildcard">The settings.</param>
    /// <exception cref="ArgumentException">A name is not one the writer may write.</exception>
    public static void CheckWildcard(WildcardSettings wildcard)
    {
        ArgumentNullException.ThrowIfNull(wildcard);
        Check(HostPattern().IsMatch(wildcard.Root), "the wildcard's root domain");
        Check(ChallengePattern().IsMatch(wildcard.ChallengeDomain), "the wildcard's challenge name");
        Check(wildcard.AuthorityDirectory is null || wildcard.AuthorityDirectory is AuthorityProduction or AuthorityStaging, "the wildcard's certificate authority");
    }

    private const string AuthorityProduction = "https://acme-v02.api.letsencrypt.org/directory";
    private const string AuthorityStaging = "https://acme-staging-v02.api.letsencrypt.org/directory";

    // A host that one certificate for "*.root" covers: exactly one label below the root (a wildcard does not reach deeper).
    private static bool IsOneLabelBelow(string host, string root) => host.Length > root.Length + 1 && host.EndsWith("." + root, StringComparison.Ordinal) && !host.AsSpan(0, host.Length - root.Length - 1).Contains('.');

    // One site block for every address below the root, with the certificate of the wildcard: the token is a placeholder that the proxy resolves from its own environment, so it is in no file the operator writes. A name that no application has answers 404 and costs no certificate.
    private static void WriteWildcard(StringBuilder text, WildcardSettings wildcard, List<RouteInstruction> routes)
    {
        text.Append("\n*.").Append(wildcard.Root).Append(" {\n\ttls {\n\t\tissuer acme {\n");
        if (wildcard.AuthorityDirectory is { } directory)
        {
            text.Append("\t\t\tdir ").Append(directory).Append('\n');
        }

        text.Append("\t\t\tdns cloudflare {env.CF_API_TOKEN}\n\t\t\tdns_challenge_override_domain ").Append(wildcard.ChallengeDomain).Append("\n\t\t\tresolvers 1.1.1.1 1.0.0.1\n\t\t}\n\t}\n\tencode zstd gzip\n");
        for (var i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            text.Append("\t@a").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" host ").Append(route.Host).Append('\n');
            text.Append("\thandle @a").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" {\n");
            if (route.RedirectTo is { } primary)
            {
                text.Append("\t\tredir https://").Append(primary).Append("{uri} permanent\n");
            }
            else
            {
                text.Append("\t\treverse_proxy ").Append(route.Application).Append('-').Append(route.Upstream).Append(':').Append(ApplicationPort.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            text.Append("\t}\n");
        }

        text.Append("\thandle {\n\t\trespond 404\n\t}\n}\n");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition)
        {
            throw new ArgumentException("The table holds " + what + " that is not written.");
        }
    }

    [GeneratedRegex(@"^(?=.{1,253}\z)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HostPattern();

    // The challenge name: a host name that may start with the "_acme-challenge" label.
    [GeneratedRegex(@"^(_acme-challenge\.)?(?=.{1,240}\z)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ChallengePattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?:[0-9]{1,5}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UpstreamPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9.-]{1,200}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailPattern();
}
