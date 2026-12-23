using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application;

/// <summary>What a client sends to add a setting or a secret.</summary>
/// <param name="Name">The name (C4 says which are refused).</param>
/// <param name="Value">The value.</param>
public sealed record CreateApplicationValue(string? Name, string? Value);

/// <summary>What a client sends to change one.</summary>
/// <param name="Value">The new value.</param>
public sealed record UpdateApplicationValue(string? Value);

/// <summary>What a client sends to add an own domain.</summary>
/// <param name="HostName">The host name; an internationalised one is stored in its ASCII form.</param>
public sealed record CreateApplicationDomain(string? HostName);

/// <summary>What an application is configured with, without any value: for everybody who may read it, and for an agent that wants to know what is missing before it deploys (C2, C5).</summary>
/// <param name="Settings">The names of the settings.</param>
/// <param name="Secrets">The names of the secrets.</param>
/// <param name="Missing">The required settings that are not set.</param>
/// <param name="HasUndeployedChanges">Whether a value changed after the last deployment.</param>
public sealed record ApplicationConfiguration(IReadOnlyList<string> Settings, IReadOnlyList<string> Secrets, IReadOnlyList<string> Missing, bool HasUndeployedChanges);

/// <summary>
/// The settings, secrets and own domains of an application (C1 to C5, N2). Each change of a value also writes the application's row, whose version lets only one of two simultaneous changes be saved:
/// that is what keeps a name from becoming both a setting and a secret, which no index can express.
/// </summary>
public sealed class ApplicationPartsService
{
    /// <summary>The most settings, and the most secrets, of one application.</summary>
    public const int MaxValues = 200;

    /// <summary>The most own domains of one application.</summary>
    public const int MaxDomains = 50;

    private readonly IApplicationPartsStore _parts;
    private readonly InstallationSettings _settings;
    private readonly RecordSecret _secrets;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly RoutingRequests _routing;

    /// <summary>Creates the service.</summary>
    public ApplicationPartsService(IApplicationPartsStore parts, InstallationSettings settings, RecordSecret secrets, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, RoutingRequests routing)
    {
        _routing = routing;
        _parts = parts;
        _settings = settings;
        _secrets = secrets;
        _unit = unit;
        _ids = ids;
        _time = time;
    }

    /// <summary>The settings with their values.</summary>
    public Task<IReadOnlyList<ApplicationSetting>> SettingsAsync(HostedApplication application, CancellationToken cancellationToken) => _parts.SettingsAsync(Id(application), cancellationToken);

    /// <summary>The secrets. The caller shows names and times, never <see cref="ApplicationSecret.ValueSecret"/>.</summary>
    public Task<IReadOnlyList<ApplicationSecret>> SecretsAsync(HostedApplication application, CancellationToken cancellationToken) => _parts.SecretsAsync(Id(application), cancellationToken);

    /// <summary>The own domains.</summary>
    public Task<IReadOnlyList<ApplicationDomain>> DomainsAsync(HostedApplication application, CancellationToken cancellationToken) => _parts.DomainsAsync(Id(application), cancellationToken);

    /// <summary>What is configured and what is missing.</summary>
    public async Task<ApplicationConfiguration> ConfigurationAsync(HostedApplication application, CancellationToken cancellationToken)
    {
        var settings = (await SettingsAsync(application, cancellationToken).ConfigureAwait(false)).Select(static s => s.Name).ToList();
        var secrets = (await SecretsAsync(application, cancellationToken).ConfigureAwait(false)).Select(static s => s.Name).ToList();
        var missing = ValueNames.Required(application.TenancyMode, application.SignInMode).Where(r => !settings.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        return new ApplicationConfiguration(settings, secrets, missing, application.HasUndeployedChanges);
    }

    /// <summary>Adds a setting.</summary>
    public async Task<ApplicationSetting> AddSettingAsync(HostedApplication application, CreateApplicationValue request, CancellationToken cancellationToken)
    {
        var (name, value) = await CheckNewAsync(application, request, secret: false, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var setting = new ApplicationSetting { Id = _ids.NewId(), ApplicationId = application.Id, Name = name, Value = value, CreatedAt = now, UpdatedAt = now };
        _parts.Add(setting);
        await SaveNewAsync(application, name, now, cancellationToken).ConfigureAwait(false);
        return setting;
    }

    /// <summary>Adds a secret.</summary>
    public async Task<ApplicationSecret> AddSecretAsync(HostedApplication application, CreateApplicationValue request, CancellationToken cancellationToken)
    {
        var (name, value) = await CheckNewAsync(application, request, secret: true, cancellationToken).ConfigureAwait(false);
        var (now, id) = (_time.GetUtcNow(), _ids.NewId());
        var secret = new ApplicationSecret { Id = id, ApplicationId = application.Id, Name = name, ValueSecret = _secrets.Protect(ApplicationSecrets.Value, id, value), SetAt = now, CreatedAt = now, UpdatedAt = now };
        _parts.Add(secret);
        await SaveNewAsync(application, name, now, cancellationToken).ConfigureAwait(false);
        return secret;
    }

    /// <summary>Changes a setting. The caller has checked the precondition of its version.</summary>
    public async Task ChangeAsync(HostedApplication application, ApplicationSetting setting, UpdateApplicationValue request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        HostedApplicationService.ThrowIfRemoved(application);
        ThrowIfGeneratedByClient(application, setting.Name);
        var now = _time.GetUtcNow();
        setting.Value = CheckValue(request?.Value);
        setting.UpdatedAt = now;
        await SaveAsync(application, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sets a secret again. The caller has checked the precondition of its version.</summary>
    public async Task ChangeAsync(HostedApplication application, ApplicationSecret secret, UpdateApplicationValue request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        HostedApplicationService.ThrowIfRemoved(application);
        ThrowIfGenerated(secret);
        var now = _time.GetUtcNow();
        secret.ValueSecret = _secrets.Protect(ApplicationSecrets.Value, secret.Id, CheckValue(request?.Value));
        secret.SetAt = now;
        secret.UpdatedAt = now;
        await SaveAsync(application, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clears a setting.</summary>
    public Task RemoveAsync(HostedApplication application, ApplicationSetting setting, CancellationToken cancellationToken)
    {
        HostedApplicationService.ThrowIfRemoved(application);
        ThrowIfGeneratedByClient(application, setting.Name);
        _parts.Remove(setting);
        return SaveAsync(application, _time.GetUtcNow(), cancellationToken);
    }

    /// <summary>Clears a secret; a generated one stays (C3).</summary>
    public Task RemoveAsync(HostedApplication application, ApplicationSecret secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        HostedApplicationService.ThrowIfRemoved(application);
        ThrowIfGenerated(secret);
        _parts.Remove(secret);
        return SaveAsync(application, _time.GetUtcNow(), cancellationToken);
    }

    /// <summary>Adds an own domain, pending until the operator has seen it (N2, N3).</summary>
    public async Task<ApplicationDomain> AddDomainAsync(HostedApplication application, CreateApplicationDomain request, CancellationToken cancellationToken)
    {
        HostedApplicationService.ThrowIfRemoved(application);
        if (string.IsNullOrWhiteSpace(request?.HostName))
        {
            throw new EolentValidationException([ValidationItem.Required("/hostName")]);
        }

        if (!await _settings.OwnDomainsAllowedAsync(cancellationToken).ConfigureAwait(false))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.DomainsNotAllowed);
        }

        var host = HostNames.Normalize(request.HostName) ?? throw new EolentValidationException([ValidationItem.Invalid("/hostName")]);
        if (await _settings.RootDomainAsync(cancellationToken).ConfigureAwait(false) is { } root && HostNames.IsUnder(host, root))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.DomainUnderRoot, ("hostName", host));
        }

        if ((await DomainsAsync(application, cancellationToken).ConfigureAwait(false)).Count >= MaxDomains)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.TooMany, ("max", MaxDomains));
        }

        var now = _time.GetUtcNow();
        var domain = new ApplicationDomain { Id = _ids.NewId(), ApplicationId = application.Id, HostName = host, ChecksEndAt = now + ApplicationDomain.CheckPeriod, CreatedAt = now, UpdatedAt = now };
        _parts.Add(domain);

        // The operator looks at once instead of in five minutes; the task is saved with the domain.
        await _routing.RequestCheckAsync(application.Id, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.DomainTaken, ("hostName", host));
        }

        return domain;
    }

    /// <summary>Removes an own domain.</summary>
    public Task RemoveAsync(HostedApplication application, ApplicationDomain domain, CancellationToken cancellationToken)
    {
        HostedApplicationService.ThrowIfRemoved(application);
        _parts.Remove(domain);
        return RemoveSavedAsync(application, cancellationToken);
    }

    private async Task RemoveSavedAsync(HostedApplication application, CancellationToken cancellationToken)
    {
        // An address that goes away leaves the proxy.
        await _routing.RequestAsync(application.Id, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string Name, string Value)> CheckNewAsync(HostedApplication application, CreateApplicationValue request, bool secret, CancellationToken cancellationToken)
    {
        HostedApplicationService.ThrowIfRemoved(application);
        if (string.IsNullOrEmpty(request?.Name))
        {
            throw new EolentValidationException([ValidationItem.Required("/name")]);
        }

        var name = request.Name;
        if (!ValueNames.IsValid(name))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/name")]);
        }

        if (ValueNames.IsReserved(name) || IsGeneratedByClient(application, name))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.Reserved, ("name", name));
        }

        // The settings that any mode requires are never secrets, whatever the modes are now: they can change until the first deployment,
        // and a secret with such a name would then count as missing and be in the way of the setting.
        if (secret && ValueNames.Required(TenancyModes.OneOrganisation, SignInModes.Oidc).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/name")]);
        }

        var value = CheckValue(request.Value);
        var settings = await SettingsAsync(application, cancellationToken).ConfigureAwait(false);
        var secrets = await SecretsAsync(application, cancellationToken).ConfigureAwait(false);
        if (settings.Select(static s => s.Name).Concat(secrets.Select(static s => s.Name)).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.NameTaken, ("name", name));
        }

        if ((secret ? secrets.Count : settings.Count) >= MaxValues)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.TooMany, ("max", MaxValues));
        }

        return (name, value);
    }

    // The message never holds the value: it may be a secret.
    private static string CheckValue(string? value)
        => string.IsNullOrEmpty(value) ? throw new EolentValidationException([ValidationItem.Required("/value")])
            : value.Length > ValueNames.MaxValueLength || value.Contains('\0', StringComparison.Ordinal) ? throw new EolentValidationException([ValidationItem.Invalid("/value")])
            : value;

    // A hosted application's identity settings come from its client at the identity provider (a name that a secret could not take either).
    private static bool IsGeneratedByClient(HostedApplication application, string name)
        => application.SignInMode == SignInModes.Hosted && ValueNames.HostedGenerated.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static void ThrowIfGeneratedByClient(HostedApplication application, string name)
    {
        if (IsGeneratedByClient(application, name))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.Reserved, ("name", name));
        }
    }

    private static void ThrowIfGenerated(ApplicationSecret secret)
    {
        if (secret.Generated)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.Reserved, ("name", secret.Name));
        }
    }

    private async Task SaveNewAsync(HostedApplication application, string name, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await SaveAsync(application, now, cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.NameTaken, ("name", name));
        }
    }

    private async Task SaveAsync(HostedApplication application, DateTimeOffset now, CancellationToken cancellationToken)
    {
        application.MarkSettingsChanged(now);
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            // The client sent no version of the application, so a 412 would name a precondition it never made.
            throw ApplicationErrors.Conflict(ApplicationErrors.Busy);
        }
    }

    private static Guid Id(HostedApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.Id;
    }
}
