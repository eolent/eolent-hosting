using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application;

/// <summary>The data of <see cref="HostedApplicationService.CreatedEvent"/>: ids and the short name, never a person or a value (PRD, section 7).</summary>
public sealed record ApplicationCreated(Guid ApplicationId, string Slug);

/// <summary>The use cases of an application: create, change, read (A1, A2, A6).</summary>
public sealed class HostedApplicationService : IHostedApplicationLookup
{
    /// <summary>Published when an application was created.</summary>
    public const string CreatedEvent = "applications.application.created";

    private readonly IHostedApplicationStore _store;
    private readonly IApplicationPartsStore _parts;
    private readonly GeneratedSecrets _generated;
    private readonly InstallationSettings _settings;
    private readonly IUnitOfWork _unit;
    private readonly IOutbox _outbox;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly ISignInClients _signIn;

    /// <summary>Creates the service.</summary>
    public HostedApplicationService(IHostedApplicationStore store, IApplicationPartsStore parts, GeneratedSecrets generated, InstallationSettings settings, IUnitOfWork unit, IOutbox outbox, IIdGenerator ids, TimeProvider time, ISignInClients signIn)
    {
        _signIn = signIn;
        _store = store;
        _parts = parts;
        _generated = generated;
        _settings = settings;
        _unit = unit;
        _outbox = outbox;
        _ids = ids;
        _time = time;
    }

    /// <summary>Creates an application with the secrets the system makes for it (A1, A2, C3).</summary>
    public async Task<HostedApplication> CreateAsync(CreateHostedApplication request, string? creatorEmail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateHostedApplicationValidator().Validate(request).ThrowIfInvalid();

        var now = _time.GetUtcNow();
        var entity = new HostedApplication
        {
            Id = _ids.NewId(),
            Name = request.Name,
            Slug = request.Slug,
            MemoryMegabytes = request.MemoryMegabytes ?? await _settings.DefaultMemoryMegabytesAsync(cancellationToken).ConfigureAwait(false),
            DatabaseMegabytes = request.DatabaseMegabytes ?? HostedApplication.DefaultDatabaseMegabytes,
            CreatedAt = now,
            UpdatedAt = now,
        };
        entity.SetModes(request.TenancyMode ?? TenancyModes.OneOrganisation, request.SignInMode ?? (_signIn.IsAvailable ? SignInModes.Hosted : SignInModes.Oidc));
        var signInClient = entity.SignInMode == SignInModes.Hosted ? await MakeSignInClientAsync(entity, cancellationToken).ConfigureAwait(false) : null;

        // Never from the request: whether an application may reach the internet is set from its plan, by people who may (SetEgressAsync).
        entity.SetEgress(await _settings.EgressDefaultAsync(cancellationToken).ConfigureAwait(false), now);
        _store.Add(entity);
        _generated.Align(entity, [], now);
        if (signInClient is not null)
        {
            AddHostedSettings(entity, signInClient, request.AdministratorEmail, creatorEmail, now);
        }

        _outbox.Publish(CreatedEvent, new ApplicationCreated(entity.Id, entity.Slug), entity.Id.ToString());
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException)
        {
            // The client was made before the row was saved; a row that was refused leaves no client behind (the reconciler finds one that this misses).
            await ForgetSignInClientAsync(signInClient, cancellationToken).ConfigureAwait(false);

            // The only unique index a new row can meet is the one of the short name (X2).
            throw ApplicationErrors.Conflict(ApplicationErrors.SlugTaken, ("slug", request.Slug));
        }

        return entity;
    }

    // The settings that the client at the identity provider gives the application (plan HOSTING-APP-SIGN-IN-PLAN, AD2, AD7): the system writes them, nobody sets them by hand. The first administrator is the address given,
    // or the creator's own when the identity provider says it is verified.
    private void AddHostedSettings(HostedApplication entity, SignInClient client, string? given, string? creatorEmail, DateTimeOffset now)
    {
        var values = new List<(string Name, string Value)>
        {
            (ValueNames.Authority, _signIn.Authority),
            (ValueNames.Audience, client.ProjectId),
            (ValueNames.WebClientId, client.ClientId),
            (ValueNames.WebScope, SignInAddresses.Scope(client.ProjectId)),
        };
        var administrator = string.IsNullOrWhiteSpace(given) ? creatorEmail : given.Trim();
        if (entity.TenancyMode == TenancyModes.OneOrganisation && !string.IsNullOrEmpty(administrator))
        {
            values.Add((ValueNames.AdministratorEmail, administrator));
        }

        foreach (var (name, value) in values)
        {
            _parts.Add(new ApplicationSetting { Id = _ids.NewId(), ApplicationId = entity.Id, Name = name, Value = value, CreatedAt = now, UpdatedAt = now });
        }
    }

    // Makes the project and the client at the identity provider, before the row is saved: an application that could not get one is not made (plan HOSTING-APP-SIGN-IN-PLAN, AD1).
    private async Task<SignInClient> MakeSignInClientAsync(HostedApplication entity, CancellationToken cancellationToken)
    {
        if (!_signIn.IsAvailable)
        {
            throw ApplicationErrors.NoSignInClient();
        }

        try
        {
            var hosts = SignInAddresses.Hosts(entity.Slug, await _settings.RootDomainAsync(cancellationToken).ConfigureAwait(false), []);
            var client = await _signIn.EnsureAsync(entity.Id, hosts, cancellationToken).ConfigureAwait(false);
            entity.SetSignInClient(client.ProjectId, client.ClientId);
            return client;
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException)
        {
            throw ApplicationErrors.NoSignInClient();
        }
    }

    private async Task ForgetSignInClientAsync(SignInClient? client, CancellationToken cancellationToken)
    {
        if (client is null)
        {
            return;
        }

        try
        {
            _ = await _signIn.DeleteAsync(client.ProjectId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // Left for the reconciler: a project of the organisation that no application owns.
        }
    }

    /// <summary>One application of the current tenant; <see cref="EolentException.NotFound"/> when there is none.</summary>
    public async Task<HostedApplication> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Applies a change to a loaded application and saves it. The caller has already checked the precondition of the version.</summary>
    public async Task UpdateAsync(HostedApplication entity, UpdateHostedApplication change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(change);
        ThrowIfRemoved(entity);
        new UpdateHostedApplicationValidator().Validate(change).ThrowIfInvalid();

        var (tenancy, signIn) = (change.TenancyMode ?? entity.TenancyMode, change.SignInMode ?? entity.SignInMode);
        if (entity.ModesAreFixed && (tenancy != entity.TenancyMode || signIn != entity.SignInMode))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.ModesFixed);
        }

        if (change == new UpdateHostedApplication())
        {
            return;
        }

        if (signIn != entity.SignInMode && (signIn == SignInModes.Hosted || entity.SignInMode == SignInModes.Hosted))
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.SignInFixed);
        }

        var now = _time.GetUtcNow();
        if (signIn != entity.SignInMode)
        {
            entity.SetModes(tenancy, signIn);
            _generated.Align(entity, await _parts.SecretsAsync(entity.Id, cancellationToken).ConfigureAwait(false), now);
        }

        entity.SetModes(tenancy, signIn);
        entity.Name = change.Name ?? entity.Name;
        entity.MemoryMegabytes = change.MemoryMegabytes ?? entity.MemoryMegabytes;
        entity.DatabaseMegabytes = change.DatabaseMegabytes ?? entity.DatabaseMegabytes;
        entity.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sets whether the application may reach the internet. It takes effect with the next deployment, which also asks the operator for the list of allowed hosts when the application is closed.</summary>
    public async Task SetEgressAsync(HostedApplication entity, string mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ThrowIfRemoved(entity);
        if (!EgressModes.All.Contains(mode))
        {
            throw new EolentValidationException([ValidationItem.Invalid("/mode")]);
        }

        if (entity.SetEgress(mode, _time.GetUtcNow()))
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>How many applications the tenant has.</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken) => _store.CountAsync(cancellationToken);

    /// <summary>The applications whose name or short name contains the text (the case does not matter), at most <paramref name="limit"/>: the search of the list (<c>q</c>).</summary>
    public async Task<IReadOnlyList<HostedApplication>> FindAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IHostedApplicationLookup.MaxItems);
        return await _store.SearchAsync(text, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A page of the list.</summary>
    public Task<ListPage<HostedApplication>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken) => _store.ListAsync(limit, after, cancellationToken);

    /// <inheritdoc />
    public async Task<HostedApplicationInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : Info(entity);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplicationInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IHostedApplicationLookup.MaxItems);
        return [.. (await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false)).Select(Info)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplicationInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => [.. (await FindAsync(text, limit, cancellationToken).ConfigureAwait(false)).Select(Info)];

    internal static void ThrowIfRemoved(HostedApplication entity)
    {
        if (entity.IsRemoved)
        {
            throw ApplicationErrors.Conflict(ApplicationErrors.Removed);
        }
    }

    private static HostedApplicationInfo Info(HostedApplication entity) => new(entity.Id, entity.Name, entity.Slug);
}
