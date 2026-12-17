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
    /// <exception cref="ArgumentException">A value is not one that the renderer may write.</exception>
    public ServerProfile(string imageRepositoryPrefix = "eolent-app", string databaseHost = "postgres", int databasePort = 5432)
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

    [GeneratedRegex(@"^[a-z0-9]+([._/-][a-z0-9]+)*\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ImagePrefixPattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HostNamePattern();
}
