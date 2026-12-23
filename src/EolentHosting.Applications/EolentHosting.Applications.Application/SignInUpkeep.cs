using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using EolentHosting.Applications.Domain;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Applications.Application;

/// <summary>
/// Keeps the redirect and post-logout addresses of the sign-in clients in step with the addresses of the applications (plan HOSTING-APP-SIGN-IN-PLAN, AD5, C3): the address under the root domain and every active own domain,
/// each as <c>https://host/callback</c> and <c>https://host</c>. The comparison is by the exact strings: the identity provider compares them that way.
/// </summary>
public sealed partial class SignInUpkeep(IHostedApplicationStore applications, IApplicationPartsStore parts, InstallationSettings settings, ISignInClients signIn, ILogger<SignInUpkeep> logger)
{
    /// <summary>Looks at every hosted application of the current tenant and sets the addresses of those that differ. Returns how many were set.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (!signIn.IsAvailable)
        {
            return 0;
        }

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
                    // The client is gone at the provider: that is for the reconciler of removals and losses (C5).
                    LogMissing(logger, row.Id);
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
            catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException) when(!cancellationToken.IsCancellationRequested)
            {
                // Not fatal for the others; the next run tries again.
                LogFailed(logger, row.Id, exception.GetType().Name);
            }
            }

            return changed;
        }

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
