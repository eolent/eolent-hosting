using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application;

/// <summary>The protected column of the module (hub ADR 0026). Registered by the module, so the platform encrypts it again when the key ring changes.</summary>
public static class ApplicationSecrets
{
    /// <summary>The table of the secrets.</summary>
    public const string Table = "applications_secrets";

    /// <summary>The value of a secret.</summary>
    public static readonly SecretColumn Value = new("applications", nameof(ApplicationSecret), nameof(ApplicationSecret.ValueSecret), Table, nameof(ApplicationSecret.Id), true);
}

/// <summary>Makes the secrets that people cannot set (C3).</summary>
public sealed class GeneratedSecrets(IApplicationPartsStore parts, RecordSecret secrets, IIdGenerator ids)
{
    /// <summary>Adds the generated secrets the sign-in mode needs and removes those it does not. The modes change only before the first deployment, so a removed one was never used.</summary>
    public void Align(HostedApplication application, IReadOnlyList<ApplicationSecret> existing, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(existing);
        var wanted = ValueNames.GeneratedFor(application.SignInMode);
        foreach (var gone in existing.Where(s => s.Generated && !wanted.Contains(s.Name)))
        {
            parts.Remove(gone);
        }

        foreach (var name in wanted.Where(n => !existing.Any(s => s.Name == n)))
        {
            var id = ids.NewId();
            // 32 random bytes as hexadecimal digits: safe in a connection string and long enough for HS256.
            var value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            parts.Add(new ApplicationSecret { Id = id, ApplicationId = application.Id, Name = name, ValueSecret = secrets.Protect(ApplicationSecrets.Value, id, value), Generated = true, SetAt = now, CreatedAt = now, UpdatedAt = now });
        }

        application.MarkSettingsChanged(now);
    }
}

/// <summary>The settings of the installation that this module reads (ERD, section 2).</summary>
public sealed class InstallationSettings(ISettings settings)
{
    /// <summary>The domain under which every application gets an address (N1).</summary>
    public const string RootDomain = "Applications.RootDomain";

    /// <summary>Whether an application may have domains of its own (N2); the dev hosting does not allow them, production does.</summary>
    public const string OwnDomains = "Applications.OwnDomains";

    /// <summary>The memory limit of a new application (A6).</summary>
    public const string DefaultMemoryMegabytes = "Applications.DefaultMemoryMegabytes";

    /// <summary>The largest archive (U1).</summary>
    public const string MaxUploadMegabytes = "Applications.MaxUploadMegabytes";

    /// <summary>The most an archive may unpack to (U1).</summary>
    public const string MaxUnpackedMegabytes = "Applications.MaxUnpackedMegabytes";

    /// <summary>How many built releases are kept beside the running and the previous one (R4).</summary>
    public const string KeptReleases = "Applications.KeptReleases";

    private const long Megabyte = 1024 * 1024;

    /// <summary>The root domain in its normal form, or null when there is none or the setting is not a host name.</summary>
    public async Task<string?> RootDomainAsync(CancellationToken cancellationToken)
        => HostNames.Normalize(await settings.GetAsync<string>(RootDomain, cancellationToken: cancellationToken).ConfigureAwait(false));

    /// <summary>Whether own domains are allowed on this installation: on unless the setting says off.</summary>
    public async Task<bool> OwnDomainsAllowedAsync(CancellationToken cancellationToken)
        => await settings.GetAsync<bool>(OwnDomains, cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>The default memory limit, kept inside the limits an application may have.</summary>
    public async Task<int> DefaultMemoryMegabytesAsync(CancellationToken cancellationToken)
        => Math.Clamp(await settings.GetAsync<int>(DefaultMemoryMegabytes, cancellationToken: cancellationToken).ConfigureAwait(false), HostedApplication.MinMemoryMegabytes, HostedApplication.MaxMemoryMegabytes);

    /// <summary>The largest archive in bytes, between 1 MB and 2 GB whatever the setting says.</summary>
    public async Task<long> MaxUploadBytesAsync(CancellationToken cancellationToken)
        => Math.Clamp(await settings.GetAsync<int>(MaxUploadMegabytes, cancellationToken: cancellationToken).ConfigureAwait(false), 1, 2048) * Megabyte;

    /// <summary>The most an archive may unpack to in bytes, between 1 MB and 10 GB.</summary>
    public async Task<long> MaxUnpackedBytesAsync(CancellationToken cancellationToken)
        => Math.Clamp(await settings.GetAsync<int>(MaxUnpackedMegabytes, cancellationToken: cancellationToken).ConfigureAwait(false), 1, 10_240) * Megabyte;

    /// <summary>How many built releases are kept, between 1 and 100.</summary>
    public async Task<int> KeptReleasesAsync(CancellationToken cancellationToken)
        => Math.Clamp(await settings.GetAsync<int>(KeptReleases, cancellationToken: cancellationToken).ConfigureAwait(false), 1, 100);
}
