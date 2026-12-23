using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Persistence;
using EolentHosting.Applications.Domain;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Applications.Application;

/// <summary>
/// Keeps the redirect and post-logout addresses of the sign-in clients in step with the addresses of the applications (plan HOSTING-APP-SIGN-IN-PLAN, AD5, C3): the address under the root domain and every active own domain,
/// each as <c>https://host/callback</c> and <c>https://host</c>. The comparison is by the exact strings: the identity provider compares them that way.
/// </summary>
public sealed partial class SignInUpkeep(IHostedApplicationStore applications, IApplicationPartsStore parts, InstallationSettings settings, ISignInClients signIn, IUnitOfWork unit, TimeProvider time, ILogger<SignInUpkeep> logger)
{
    /// <summary>Looks at every hosted application of the current tenant and sets the addresses of those that differ. Returns how many were set.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (!signIn.IsAvailable)
        {
            return 0;
        }

        // The addresses first: a backlog of removals at a provider that is slow must not use up the minute that the addresses need.
        var changed = await KeepAddressesAsync(cancellationToken).ConfigureAwait(false);
        await RetryRemovalsAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    private async Task<int> KeepAddressesAsync(CancellationToken cancellationToken)
    {
        var rows = await applications.WithSignInClientsAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return 0;
        }

        var root = await settings.RootDomainAsync(cancellationToken).ConfigureAwait(false);
        var domains = (await parts.DomainsOfAsync([.. rows.Select(static r => r.Id)], cancellationToken).ConfigureAwait(false)).Where(static d => d.State == DomainStates.Active).ToLookup(static d => d.ApplicationId);
        var changed = 0;
        // In a different order at each run: a run that is cut short by the timeout does not always leave the same applications for last.
        foreach (var row in rows.OrderBy(static _ => Random.Shared.Next()))
        {
            var client = new SignInClient(row.SignInProjectId!, row.SignInClientId!);
            var hosts = SignInAddresses.Hosts(row.Slug, root, domains[row.Id]);
            try
            {
                var state = await signIn.GetAsync(client, cancellationToken).ConfigureAwait(false);
                if (state is null)
                {
                    // The client is gone at the provider (deleted by hand, or a restored provider): a new one is made, and the application needs a new web build (C5).
                    LogMissing(logger, row.Id);
                    await RecreateAsync(row.Id, hosts, cancellationToken).ConfigureAwait(false);
                    changed++;
                    continue;
                }

                if (SignInAddresses.Matches(state, hosts))
                {
                    continue;
                }

                await signIn.SetAddressesAsync(client, hosts, cancellationToken).ConfigureAwait(false);
                changed++;
                LogSet(logger, row.Id, hosts.Count);
            }
            catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
            {
                // Not fatal for the others; the next run tries again.
                LogFailed(logger, row.Id, exception.GetType().Name);
            }
        }

        return changed;
    }

    // The project of a removed application is deleted at the provider; the record says when that was confirmed. Until then the next run tries again (C5).
    private async Task RetryRemovalsAsync(CancellationToken cancellationToken)
    {
        foreach (var row in await applications.RemovedWithClientsAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                if (await signIn.DeleteAsync(row.SignInProjectId!, cancellationToken).ConfigureAwait(false))
                {
                    row.MarkSignInClientDeleted(time.GetUtcNow());
                    await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, row.Id, exception.GetType().Name);
            }
        }
    }

    // Makes the client again (a new id), and gives the application the new settings: it wants a new web build, which the next deployment does (the application's page shows the undeployed change).
    private async Task RecreateAsync(Guid applicationId, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        var entity = await applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.IsRemoved)
        {
            return;
        }

        var client = await signIn.EnsureAsync(entity.Id, hosts, cancellationToken).ConfigureAwait(false);
        entity.SetSignInClient(client.ProjectId, client.ClientId);
        var now = time.GetUtcNow();
        foreach (var setting in await parts.SettingsAsync(entity.Id, cancellationToken).ConfigureAwait(false))
        {
            var value = setting.Name switch
            {
                ValueNames.Audience => client.ProjectId,
                ValueNames.WebClientId => client.ClientId,
                ValueNames.WebScope => SignInAddresses.Scope(client.ProjectId),
                _ => null,
            };
            if (value is not null && setting.Value != value)
            {
                setting.Value = value;
                setting.UpdatedAt = now;
            }
        }

        entity.MarkSettingsChanged(now);
        await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogRecreated(logger, entity.Id);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sign-in client of application {ApplicationId} was made again; its web project needs a new build")]
    private static partial void LogRecreated(ILogger logger, Guid applicationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in addresses of application {ApplicationId} set ({Hosts} hosts)")]
    private static partial void LogSet(ILogger logger, Guid applicationId, int hosts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sign-in client of application {ApplicationId} is not at the identity provider")]
    private static partial void LogMissing(ILogger logger, Guid applicationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sign-in addresses of application {ApplicationId} could not be checked or set ({Error})")]
    private static partial void LogFailed(ILogger logger, Guid applicationId, string error);
}

/// <summary>Every minute: sets the addresses of the sign-in clients that differ from the application's addresses (C3).</summary>
public sealed class SignInUpkeepJob(SignInUpkeep upkeep) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.SignIn.Upkeep";

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken) => _ = await upkeep.RunAsync(cancellationToken).ConfigureAwait(false);
}
