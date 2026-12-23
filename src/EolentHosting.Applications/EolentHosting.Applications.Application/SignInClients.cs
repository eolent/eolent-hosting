using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application;

/// <summary>The ids of the sign-in client that was made for an application at the identity provider.</summary>
/// <param name="ProjectId">The project (it is the audience of the access tokens).</param>
/// <param name="ClientId">The web client in it (the <c>WEB_CLIENT_ID</c>).</param>
public sealed record SignInClient(string ProjectId, string ClientId);

/// <summary>What the identity provider holds for one client, as the reconciler compares it with the records.</summary>
/// <param name="RedirectUris">The redirect addresses.</param>
/// <param name="PostLogoutRedirectUris">The post-logout addresses.</param>
/// <param name="GrantTypes">The grant types.</param>
public sealed record SignInClientState(IReadOnlyList<string> RedirectUris, IReadOnlyList<string> PostLogoutRedirectUris, IReadOnlyList<string> GrantTypes);

/// <summary>What the dedicated organisation holds: the check of the reconciler (plan HOSTING-APP-SIGN-IN-PLAN, C5).</summary>
/// <param name="Projects">Project id and name of every project.</param>
/// <param name="MemberUserIds">The users that are members of the organisation (the machine user is one).</param>
/// <param name="UserNames">The user names of the organisation (the machine user is one).</param>
public sealed record SignInOrganisation(IReadOnlyList<(string Id, string Name)> Projects, IReadOnlyList<string> MemberUserIds, IReadOnlyList<string> UserNames);

/// <summary>The identity provider's side of a hosted application's sign-in (plan HOSTING-APP-SIGN-IN-PLAN, AD1, AD4). The implementation holds the narrow credential; the Console is the only caller.</summary>
public interface ISignInClients
{
    /// <summary>Whether this installation can make clients (the identity provider and its credential are configured). Without it the sign-in mode <c>Hosted</c> is refused.</summary>
    bool IsAvailable { get; }

    /// <summary>The issuer's address that tokens carry: the <c>AUTHENTICATION_AUTHORITY</c> of a hosted application.</summary>
    string Authority { get; }

    /// <summary>Makes the project and the web client of the application, or finds the ones an earlier try made (by the name the project has). Idempotent.</summary>
    /// <param name="applicationId">The application's own id: the project is named after it.</param>
    /// <param name="hosts">The host names the application is reached at.</param>
    /// <param name="cancellationToken">The token.</param>
    Task<SignInClient> EnsureAsync(Guid applicationId, IReadOnlyList<string> hosts, CancellationToken cancellationToken);

    /// <summary>What the identity provider holds for the client; null when the client or the project is gone.</summary>
    /// <param name="client">The ids.</param>
    /// <param name="cancellationToken">The token.</param>
    Task<SignInClientState?> GetAsync(SignInClient client, CancellationToken cancellationToken);

    /// <summary>Sets the redirect and post-logout addresses to exactly those of these hosts, and the grant types to the ones the web project needs.</summary>
    /// <param name="client">The ids.</param>
    /// <param name="hosts">The host names.</param>
    /// <param name="cancellationToken">The token.</param>
    Task SetAddressesAsync(SignInClient client, IReadOnlyList<string> hosts, CancellationToken cancellationToken);

    /// <summary>Deletes the project (and with it the client).</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">The token.</param>
    /// <returns>True when it is gone afterwards: deleted now, or it was not there.</returns>
    Task<bool> DeleteAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>Everything the dedicated organisation holds.</summary>
    /// <param name="cancellationToken">The token.</param>
    Task<SignInOrganisation> InspectAsync(CancellationToken cancellationToken);
}

/// <summary>The answer when the installation has no identity provider to make clients at.</summary>
public sealed class UnavailableSignInClients : ISignInClients
{
    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public string Authority => string.Empty;

    /// <inheritdoc />
    public Task<SignInClient> EnsureAsync(Guid applicationId, IReadOnlyList<string> hosts, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<SignInClientState?> GetAsync(SignInClient client, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task SetAddressesAsync(SignInClient client, IReadOnlyList<string> hosts, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string projectId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<SignInOrganisation> InspectAsync(CancellationToken cancellationToken) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new("This installation has no identity provider to make sign-in clients at.");
}

/// <summary>The exact addresses a client gets (plan section 9, answer e): the web project's own paths.</summary>
public static class SignInAddresses
{
    /// <summary>The redirect address of a host: the page that finishes the sign-in.</summary>
    public static string Redirect(string host) => "https://" + host + "/callback";

    /// <summary>The post-logout address of a host: the origin, with no trailing slash (the web project sends it so, and the provider compares exactly).</summary>
    public static string PostLogout(string host) => "https://" + host;

    /// <summary>The scope the web project asks for: the profile, a refresh token, and the project's audience.</summary>
    public static string Scope(string projectId) => "openid profile email offline_access urn:zitadel:iam:org:project:id:" + projectId + ":aud";

    /// <summary>Whether the client's registered addresses and grants are exactly those of <paramref name="hosts"/> (compared as sets of exact strings).</summary>
    public static bool Matches(SignInClientState state, IReadOnlyList<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(hosts);
        return state.RedirectUris.ToHashSet(StringComparer.Ordinal).SetEquals(hosts.Select(Redirect))
            && state.PostLogoutRedirectUris.ToHashSet(StringComparer.Ordinal).SetEquals(hosts.Select(PostLogout))
            && state.GrantTypes.ToHashSet(StringComparer.Ordinal).SetEquals(["OIDC_GRANT_TYPE_AUTHORIZATION_CODE", "OIDC_GRANT_TYPE_REFRESH_TOKEN"]);
    }

    /// <summary>The hosts an application is reached at: under the root domain, then each own domain that is active. Before an address is known a name that cannot resolve stands in, because the provider wants one redirect address.</summary>
    public static IReadOnlyList<string> Hosts(string slug, string? rootDomain, IEnumerable<ApplicationDomain> ownDomains)
    {
        var hosts = new List<string>();
        if (!string.IsNullOrEmpty(rootDomain))
        {
            hosts.Add(slug + "." + rootDomain);
        }

        hosts.AddRange(ownDomains.Where(static d => d.State == DomainStates.Active).Select(static d => d.HostName).OrderBy(static h => h, StringComparer.Ordinal));
        return hosts.Count == 0 ? [slug + ".invalid"] : hosts;
    }
}
