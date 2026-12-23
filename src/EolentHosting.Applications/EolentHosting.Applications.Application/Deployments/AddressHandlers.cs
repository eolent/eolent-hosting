using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Applications.Application.Deployments;

/// <summary>Asks the operator to bring the proxy in line with the records (N1, N4, N5). It takes the queue from the provider only when it is used, because the queue itself needs every handler, and some handlers need this.</summary>
public sealed class RoutingRequests(IServiceProvider provider, IOperatorTaskStore tasks)
{
    /// <summary>Adds a routing task to the current unit of work, unless one waits already: the table is made when the task is claimed, so one that waits is enough.</summary>
    /// <param name="applicationId">The application whose change is the reason.</param>
    /// <param name="cancellationToken">The token.</param>
    public async Task RequestAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        if ((await tasks.QueuedAsync(applicationId, cancellationToken).ConfigureAwait(false)).Any(static t => t.Kind == TaskKinds.Routing))
        {
            return;
        }

        _ = await provider.GetRequiredService<IOperatorTasks>().RequestAsync(applicationId, TaskKinds.Routing, applicationId, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the operator to look at the pending own domains of an application (N3), unless that waits already.</summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="cancellationToken">The token.</param>
    public async Task RequestCheckAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        if ((await tasks.QueuedAsync(applicationId, cancellationToken).ConfigureAwait(false)).Any(static t => t.Kind == TaskKinds.DomainCheck))
        {
            return;
        }

        _ = await provider.GetRequiredService<IOperatorTasks>().RequestAsync(applicationId, TaskKinds.DomainCheck, applicationId, null, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The table of addresses (N1, N4, N5), made at the time of the claim from what is running and which domains are active.</summary>
public sealed class RoutingHandler(IHostedApplicationStore applications, InstallationSettings settings) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Routing;

    /// <summary>The routes of the applications that run and have been deployed.</summary>
    /// <param name="running">The applications.</param>
    /// <param name="web">Whether the release that each runs has a web project.</param>
    /// <param name="domains">Their own domains.</param>
    /// <param name="root">The installation's root domain, or null.</param>
    public static IReadOnlyList<RouteInstruction> Table(IEnumerable<HostedApplication> running, IReadOnlyDictionary<Guid, bool> web, IEnumerable<ApplicationDomain> domains, string? root)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(web);
        ArgumentNullException.ThrowIfNull(domains);
        var byApplication = domains.Where(static d => d.State == DomainStates.Active).ToLookup(static d => d.ApplicationId);
        return Table(
            [.. running.Where(static a => a.CurrentReleaseId is not null).Select(a => new RoutedApplication(a.Slug, web.GetValueOrDefault(a.CurrentReleaseId!.Value), [.. byApplication[a.Id].Select(static d => new RoutedDomain(d.HostName, d.IsPrimary == true))]))],
            root);
    }

    /// <summary>The routes of the applications that run, of all tenants.</summary>
    /// <param name="running">The applications with their active own domains.</param>
    /// <param name="root">The installation's root domain, or null.</param>
    public static IReadOnlyList<RouteInstruction> Table(IEnumerable<RoutedApplication> running, string? root)
    {
        ArgumentNullException.ThrowIfNull(running);
        var routes = new List<RouteInstruction>();
        foreach (var application in running)
        {
            var upstream = application.Web ? "web" : "host";
            var own = application.Domains;
            var under = string.IsNullOrEmpty(root) ? null : application.Slug + "." + root;

            // The primary address is the chosen own domain; without one, the address under the root domain; without a root domain, the first own domain (N5).
            var primary = own.FirstOrDefault(static d => d.IsPrimary)?.Host ?? under ?? own.OrderBy(static d => d.Host, StringComparer.Ordinal).FirstOrDefault()?.Host;
            foreach (var host in (under is null ? [] : new[] { under }).Concat(own.Select(static d => d.Host)))
            {
                routes.Add(new RouteInstruction(host, application.Slug, upstream, host == primary ? null : primary));
            }
        }

        return [.. routes.OrderBy(static r => r.Host, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        // The task runs in the tenant of the application that asked, but the proxy is one: the table holds every tenant's applications, or a deployment of one would drop the routes of the others.
        var running = await applications.RoutedAsync(cancellationToken).ConfigureAwait(false);
        return new RoutingInstructions(Table(running, await settings.RootDomainAsync(cancellationToken).ConfigureAwait(false)));
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Looking whether the pending own domains lead to this server (N3). A domain that does is active from then on and routed.</summary>
public sealed class DomainCheckHandler(IApplicationPartsStore parts, RoutingRequests routing, TimeProvider time) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.DomainCheck;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var domains = await parts.DomainsAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return new DomainCheckInstructions([.. domains.Where(d => d.State == DomainStates.Pending && (d.ChecksEndAt is null || d.ChecksEndAt > now)).Select(static d => d.HostName)]);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ended);
        if (ended.Outcome != TaskOutcomes.Succeeded)
        {
            return;
        }

        var result = Reports.Read(ended, new DomainCheckResult([]));
        var now = time.GetUtcNow();
        var domains = (await parts.DomainsAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false)).ToDictionary(static d => d.HostName, StringComparer.Ordinal);
        var activated = false;
        foreach (var checkedHost in result.Hosts)
        {
            if (!domains.TryGetValue(checkedHost.Host, out var domain))
            {
                continue;
            }

            if (checkedHost.Resolves)
            {
                activated |= domain.Seen(now);
            }
            else
            {
                domain.NotSeen(now, checkedHost.Note);
            }
        }

        if (activated)
        {
            await routing.RequestAsync(task.ApplicationId, cancellationToken).ConfigureAwait(false);
        }
    }
}
