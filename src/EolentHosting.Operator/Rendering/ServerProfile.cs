using System;
using System.Text.RegularExpressions;

namespace EolentHosting.Operator.Rendering;

/// <summary>What the renderer needs to know about the server, from the operator's own configuration. Nothing here comes from the Console.</summary>
public sealed partial class ServerProfile
{
    /// <summary>Creates a profile.</summary>
    /// <param name="imageRepositoryPrefix">The first part of the name of every image on this server, for example <c>eolent-app</c>. Letters, digits, and the separators <c>.</c>, <c>_</c>, <c>-</c> and <c>/</c>, all in lower case.</param>
    /// <param name="databaseHost">The name that the applications' containers use for the shared PostgreSQL on their own network.</param>
    /// <param name="databasePort">Its port.</param>
    /// <param name="sharedNetwork">Trial setting: the name of ONE existing network that every application joins, with the shared PostgreSQL on it (the applications can then reach each other's ports; their databases stay separate). Without it each application has its own network, which is what the PRD wants (F7).</param>
    /// <param name="closedNetwork">The name of the internal network of the applications that have no route out (egress block plan), or null when this server has none: a closed application is then refused.</param>
    /// <param name="egressProxy">The egress proxy as a closed application reaches it, <c>name:port</c>, or null.</param>
    /// <exception cref="ArgumentException">A value is not one that the renderer may write.</exception>
    public ServerProfile(string imageRepositoryPrefix = "eolent-app", string databaseHost = "postgres", int databasePort = 5432, string? sharedNetwork = null, string? closedNetwork = null, string? egressProxy = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(imageRepositoryPrefix);
        ArgumentException.ThrowIfNullOrEmpty(databaseHost);
        if (!ImagePrefixPattern().IsMatch(imageRepositoryPrefix))
        {
            throw new ArgumentException("The prefix of the images is not a repository name.", nameof(imageRepositoryPrefix));
        }

        if (!HostNamePattern().IsMatch(databaseHost))
        {
            throw new ArgumentException("The name of the database host is not a host name.", nameof(databaseHost));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(databasePort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(databasePort, 65535);
        if (sharedNetwork is not null && !HostNamePattern().IsMatch(sharedNetwork))
        {
            throw new ArgumentException("The name of the shared network is not a name the renderer may write.", nameof(sharedNetwork));
        }

        if (closedNetwork is not null && !HostNamePattern().IsMatch(closedNetwork))
        {
            throw new ArgumentException("The name of the closed network is not a name the renderer may write.", nameof(closedNetwork));
        }

        if (egressProxy is not null && !(EgressProxyPattern().IsMatch(egressProxy) && int.Parse(egressProxy[(egressProxy.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture) is >= 1 and <= 65535))
        {
            throw new ArgumentException("The address of the egress proxy is not name:port with a port from 1 to 65535.", nameof(egressProxy));
        }

        ClosedNetwork = closedNetwork;
        EgressProxy = egressProxy;
        SharedNetwork = sharedNetwork;
        ImageRepositoryPrefix = imageRepositoryPrefix;
        DatabaseHost = databaseHost;
        DatabasePort = databasePort;
    }

    /// <summary>The first part of the name of every image.</summary>
    public string ImageRepositoryPrefix { get; }

    /// <summary>The shared PostgreSQL, as the applications reach it.</summary>
    public string DatabaseHost { get; }

    /// <summary>Its port.</summary>
    public int DatabasePort { get; }

    /// <summary>The internal network of the applications that have no route out (egress block plan), or null when this server has none. A closed application is refused without it.</summary>
    public string? ClosedNetwork { get; }

    /// <summary>The egress proxy as a closed application reaches it, <c>name:port</c>, or null when this server has none.</summary>
    public string? EgressProxy { get; }

    /// <summary>The one network of all applications (trial), or null for a network of each own.</summary>
    public string? SharedNetwork { get; }

    [GeneratedRegex(@"^[a-z0-9]+([._/-][a-z0-9]+)*\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ImagePrefixPattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HostNamePattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?:[0-9]{1,5}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EgressProxyPattern();
}
