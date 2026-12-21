using System;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Login.Tenants;

/// <summary>
/// Makes sure that a person who signed in has a tenant of their own in the Console and that the identity provider knows which one (user metadata <see cref="MetadataKey"/>, which the claims action puts on the token as <c>tenant_id</c>).
/// Idempotent: a person who has one is left alone. A failure throws <see cref="TenantUnavailableException"/> and the sign-in is not finished, so that nobody gets a token without a tenant.
/// </summary>
public interface ITenantProvisioner
{
    /// <summary>The user metadata key that holds the tenant's id.</summary>
    public const string MetadataKey = "eolent_tenant_id";

    /// <summary>Ensures the person's tenant.</summary>
    Task EnsureAsync(string userId, string email, CancellationToken cancellationToken);
}

/// <summary>The Console or the identity provider could not give or record the person's tenant (now); the person tries again.</summary>
public sealed class TenantUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TenantUnavailableException()
        : base("The tenant could not be made.")
    {
    }

    /// <summary>Creates the exception.</summary>
    public TenantUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public TenantUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>No tenants: the page of a deployment whose Console is a single-tenant host.</summary>
internal sealed class NoTenants : ITenantProvisioner
{
    public Task EnsureAsync(string userId, string email, CancellationToken cancellationToken) => Task.CompletedTask;
}
