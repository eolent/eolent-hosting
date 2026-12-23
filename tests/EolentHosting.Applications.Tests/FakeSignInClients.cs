using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Application;

namespace EolentHosting.Applications.Tests;

/// <summary>The identity provider's projects and clients, in memory (plan HOSTING-APP-SIGN-IN-PLAN, C1): what the Console would have made and what it left behind.</summary>
public sealed class FakeSignInClients : ISignInClients
{
    private readonly Lock _lock = new();

    /// <summary>The projects: id to what they hold.</summary>
    public Dictionary<string, FakeClient> Projects { get; } = [];

    /// <summary>People and members that somebody put into the organisation.</summary>
    public List<string> People { get; } = [];

    /// <summary>When true the provider does not answer.</summary>
    public bool Down { get; set; }

    /// <summary>When false the installation has no identity provider set up.</summary>
    public bool Available { get; set; }

    /// <inheritdoc />
    public bool IsAvailable => Available;

    /// <inheritdoc />
    public string Authority => "https://issuer.example.test";

    /// <inheritdoc />
    public Task<SignInClient> EnsureAsync(Guid applicationId, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            var name = "app-" + applicationId.ToString("D");
            var existing = Projects.FirstOrDefault(p => p.Value.Name == name);
            if (existing.Key is not null)
            {
                return Task.FromResult(new SignInClient(existing.Key, existing.Value.ClientId));
            }

            var id = "p" + (Projects.Count + 1) + "-" + Guid.NewGuid().ToString("N")[..6];
            var client = new FakeClient(name, "c" + id) { Hosts = [.. hosts] };
            Projects[id] = client;
            return Task.FromResult(new SignInClient(id, client.ClientId));
        }
    }

    /// <inheritdoc />
    public Task<SignInClientState?> GetAsync(SignInClient client, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            return Task.FromResult(Projects.TryGetValue(client.ProjectId, out var p)
                ? new SignInClientState([.. p.Hosts.Select(SignInAddresses.Redirect)], [.. p.Hosts.Select(SignInAddresses.PostLogout)], ["OIDC_GRANT_TYPE_AUTHORIZATION_CODE", "OIDC_GRANT_TYPE_REFRESH_TOKEN"])
                : null);
        }
    }

    /// <inheritdoc />
    public Task SetAddressesAsync(SignInClient client, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            Projects[client.ProjectId].Hosts = [.. hosts];
            Projects[client.ProjectId].Changes++;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string projectId, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            _ = Projects.Remove(projectId);
        }

        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<SignInOrganisation> InspectAsync(CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            return Task.FromResult(new SignInOrganisation([.. Projects.Select(static p => (p.Key, p.Value.Name))], ["console-apps", .. People], ["console-apps", .. People]));
        }
    }

    private void Check()
    {
        if (Down)
        {
            throw new HttpRequestException("The identity provider does not answer.");
        }
    }

    /// <summary>One project with its client.</summary>
    public sealed class FakeClient(string name, string clientId)
    {
        /// <summary>The project's name.</summary>
        public string Name { get; } = name;

        /// <summary>The client's id.</summary>
        public string ClientId { get; } = clientId;

        /// <summary>The hosts whose addresses are registered.</summary>
        public List<string> Hosts { get; set; } = [];

        /// <summary>How often the addresses were set after the first time.</summary>
        public int Changes { get; set; }
    }
}
