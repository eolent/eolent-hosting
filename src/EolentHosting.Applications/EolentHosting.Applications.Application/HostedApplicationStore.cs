using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application;

/// <summary>The position after which the next page of a list starts: the last item of the previous page.</summary>
/// <param name="CreatedAt">When the last item was created.</param>
/// <param name="Id">Its identifier, which breaks ties between items of the same instant.</param>
public sealed record ListPosition(DateTimeOffset CreatedAt, Guid Id);

/// <summary>A page of a list, newest first.</summary>
/// <param name="Items">The items of the page, at most the limit.</param>
/// <param name="HasMore">Whether more items follow the last one.</param>
public sealed record ListPage<T>(IReadOnlyList<T> Items, bool HasMore);

/// <summary>The applications as the use cases need them; the Infrastructure layer implements it.</summary>
public interface IHostedApplicationStore
{
    /// <summary>One tracked application of the current tenant, or null.</summary>
    Task<HostedApplication?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The rows with these ids.</summary>
    Task<IReadOnlyList<HostedApplication>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The tracked rows of the applications that are not removed and have one of these short names.</summary>
    Task<IReadOnlyList<HostedApplication>> BySlugsAsync(IReadOnlyCollection<string> slugs, CancellationToken cancellationToken);

    /// <summary>The rows whose name or short name contains the text (the case does not matter), at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<HostedApplication>> SearchAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>A page of the current tenant's rows, newest first, after <paramref name="after"/> when given.</summary>
    Task<ListPage<HostedApplication>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken);

    /// <summary>How many rows the current tenant has.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken);

    /// <summary>The applications that are wanted running and are not removed: the ones that get addresses (N1).</summary>
    Task<IReadOnlyList<HostedApplication>> RunningAsync(CancellationToken cancellationToken);

    /// <summary>Everything the table of addresses needs, of the applications of all tenants: the proxy is one for the whole installation, so its table is too (N1). Read without the tenant filter, as the operator's other cross-tenant questions are.</summary>
    Task<IReadOnlyList<RoutedApplication>> RoutedAsync(CancellationToken cancellationToken);

    /// <summary>The applications of the current tenant that are not removed and have a sign-in client at the identity provider (not tracked).</summary>
    Task<IReadOnlyList<HostedApplication>> WithSignInClientsAsync(CancellationToken cancellationToken);

    /// <summary>The removed applications of the current tenant whose sign-in client is not confirmed deleted (tracked).</summary>
    Task<IReadOnlyList<HostedApplication>> RemovedWithClientsAsync(CancellationToken cancellationToken);

    /// <summary>The sign-in clients that the applications of all tenants have or had, as the records say (the reconciler compares them with the identity provider).</summary>
    Task<IReadOnlyList<SignInRecord>> SignInRecordsAsync(CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row; the unit of work saves it.</summary>
    void Add(HostedApplication entity);
}

/// <summary>What the records say about an application's client at the identity provider.</summary>
/// <param name="ApplicationId">The application.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="Removed">Whether the application is removed.</param>
/// <param name="ClientDeleted">Whether the deletion of the client was confirmed.</param>
public sealed record SignInRecord(Guid ApplicationId, string ProjectId, bool Removed, bool ClientDeleted);

/// <summary>One own domain of an application that is routed: only the active ones are given.</summary>
/// <param name="Host">The host name.</param>
/// <param name="IsPrimary">Whether it is the chosen primary domain.</param>
public sealed record RoutedDomain(string Host, bool IsPrimary);

/// <summary>An application that runs and has a release, as the table of addresses sees it.</summary>
/// <param name="Slug">The short name.</param>
/// <param name="Web">Whether the release it runs has a web project.</param>
/// <param name="Domains">Its active own domains.</param>
public sealed record RoutedApplication(string Slug, bool Web, IReadOnlyList<RoutedDomain> Domains);

/// <summary>The settings, secrets and domains of an application. An application has few of each, so they are read whole (tracked, by name).</summary>
public interface IApplicationPartsStore
{
    /// <summary>The settings.</summary>
    Task<IReadOnlyList<ApplicationSetting>> SettingsAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The secrets, with their protected text.</summary>
    Task<IReadOnlyList<ApplicationSecret>> SecretsAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The own domains.</summary>
    Task<IReadOnlyList<ApplicationDomain>> DomainsAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>The own domains of these applications, not tracked.</summary>
    Task<IReadOnlyList<ApplicationDomain>> DomainsOfAsync(IReadOnlyCollection<Guid> applicationIds, CancellationToken cancellationToken);

    /// <summary>The ids of the applications that have an own domain that is still pending and still checked by itself (N3).</summary>
    Task<IReadOnlyList<Guid>> WithPendingDomainsAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new setting, secret or domain.</summary>
    void Add(object part);

    /// <summary>Deletes one; the unit of work saves it.</summary>
    void Remove(object part);
}
