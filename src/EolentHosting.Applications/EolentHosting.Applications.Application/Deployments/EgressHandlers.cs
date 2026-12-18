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

/// <summary>Asks the operator to bring the egress proxy's list in line with the records (egress block plan). Like <see cref="RoutingRequests"/>, it takes the queue from the provider only when it is used.</summary>
public sealed class EgressRequests(IServiceProvider provider, IOperatorTaskStore tasks, IHostedApplicationStore applications)
{
    /// <summary>Adds an <c>egress.apply</c> task for this application, unless one waits already: the list is made when the task is claimed, so one that waits is enough.</summary>
    /// <param name="applicationId">The application whose deployment or change is the reason; a task belongs to an application.</param>
    /// <param name="cancellationToken">The token.</param>
    public async Task RequestAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        if ((await tasks.QueuedAsync(applicationId, cancellationToken).ConfigureAwait(false)).Any(static t => t.Kind == TaskKinds.Egress))
        {
            return;
        }

        _ = await provider.GetRequiredService<IOperatorTasks>().RequestAsync(applicationId, TaskKinds.Egress, applicationId, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The list changed and no application is the reason: asks through the first closed application that runs. Without one nothing uses the list yet; the first deployment of a closed application asks again.</summary>
    /// <param name="cancellationToken">The token.</param>
    /// <returns>Whether a task was asked for, or one waited already.</returns>
    public async Task<bool> RequestForListAsync(CancellationToken cancellationToken)
    {
        var closed = (await applications.RunningAsync(cancellationToken).ConfigureAwait(false)).Where(static a => a.Egress == EgressModes.Closed).OrderBy(static a => a.CreatedAt).FirstOrDefault();
        if (closed is null)
        {
            return false;
        }

        await RequestAsync(closed.Id, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>
/// Who may be reached by the closed applications: the installation's list, and the host of the sign-in of each closed application that uses the installation's own identity provider (G3).
/// An application's sign-in address is its own setting, so a host is added only when it is the host of the installation's issuer: an application that names another host cannot put it on the list.
/// </summary>
/// <param name="applications">The applications.</param>
/// <param name="parts">Their settings.</param>
/// <param name="settings">The installation's settings.</param>
/// <param name="issuerHost">The host of the installation's own identity provider, or null.</param>
public sealed class EgressList(IHostedApplicationStore applications, IApplicationPartsStore parts, InstallationSettings settings, string? issuerHost)
{
    /// <summary>One host of the list and why it is there.</summary>
    /// <param name="Host">The host name.</param>
    /// <param name="Application">The short name of the application whose sign-in it is; null for an entry of the installation's list.</param>
    public sealed record Entry(string Host, string? Application);

    /// <summary>The list as it stands now.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task<(IReadOnlyList<Entry> Entries, IReadOnlyList<string> Invalid)> ReadAsync(CancellationToken cancellationToken)
    {
        var (listed, invalid) = await settings.EgressAllowedHostsAsync(cancellationToken).ConfigureAwait(false);
        var entries = listed.Select(static h => new Entry(h, null)).ToList();
        foreach (var application in (await applications.RunningAsync(cancellationToken).ConfigureAwait(false)).Where(static a => a.Egress == EgressModes.Closed && a.SignInMode == SignInModes.Oidc))
        {
            var authority = (await parts.SettingsAsync(application.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(static s => DeploymentErrors.Same(s.Name, ValueNames.Authority))?.Value;
            if (EgressHosts.HostOf(authority) is { } host && host == issuerHost && !listed.Contains(host))
            {
                entries.Add(new Entry(host, application.Slug));
            }
        }

        return ([.. entries.OrderBy(static e => e.Host, StringComparer.Ordinal).ThenBy(static e => e.Application, StringComparer.Ordinal)], invalid);
    }
}

/// <summary>The list of hosts for the egress proxy, made when the task is claimed (egress block plan). Only valid names go on: the operator checks them again.</summary>
public sealed class EgressHandler(EgressList list) : IOperatorTaskHandler
{
    /// <inheritdoc />
    public string Kind => TaskKinds.Egress;

    /// <inheritdoc />
    public async Task<object> StartAsync(OperatorTaskInfo task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var (entries, _) = await list.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new EgressInstructions([.. entries.Select(static e => e.Host).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    /// <inheritdoc />
    public Task StepAsync(OperatorTaskInfo task, string reached, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EndAsync(OperatorTaskInfo task, OperatorTaskEnd ended, CancellationToken cancellationToken) => Task.CompletedTask;
}
