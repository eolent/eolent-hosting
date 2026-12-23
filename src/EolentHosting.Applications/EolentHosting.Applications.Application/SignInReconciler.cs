using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Jobs;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Applications.Application;

/// <summary>What one look at the customers' organisation found (plan HOSTING-APP-SIGN-IN-PLAN, C5).</summary>
/// <param name="Orphans">The projects (by id) that no live application owns, that are not the project of an application whose removal waits, and that the records do not know.</param>
/// <param name="Leftovers">The projects of removed applications whose deletion was confirmed and that are still there.</param>
/// <param name="Missing">The applications whose project is not there.</param>
/// <param name="Strangers">The users or members of the organisation that are not its machine user: the organisation must stay free of people.</param>
public sealed record SignInFindings(IReadOnlyList<string> Orphans, IReadOnlyList<string> Leftovers, IReadOnlyList<Guid> Missing, IReadOnlyList<string> Strangers)
{
    /// <summary>Whether everything is as it should be.</summary>
    public bool IsClean => Orphans.Count == 0 && Leftovers.Count == 0 && Missing.Count == 0 && Strangers.Count == 0;
}

/// <summary>
/// Compares what the identity provider holds in the customers' organisation with the records of all tenants and alerts when they differ: projects that nobody owns, projects that stayed after a removal was confirmed,
/// applications without a project, and any person in the organisation (the machine user can make users there, so the organisation must be watched, not trusted). It only reports: the removal and the new client are done by
/// the upkeep, per tenant, and an orphan is never deleted here (a project made a moment before its row is saved looks like one).
/// </summary>
public sealed partial class SignInReconciler(IHostedApplicationStore applications, ISignInClients signIn, ILogger<SignInReconciler> logger)
{
    /// <summary>The name of the organisation's one machine user.</summary>
    public const string MachineUser = "console-apps";

    private static readonly Meter Meter = new("EolentHosting.Applications.SignIn");
    private static readonly Counter<long> FindingsCounter = Meter.CreateCounter<long>("eolent_signin_reconcile_findings", description: "Findings of the reconciler of the sign-in clients, by kind (orphan, leftover, missing, stranger). Any rate above zero is an alert.");

    /// <summary>Looks and reports. Returns what it found.</summary>
    /// <param name="cancellationToken">The token.</param>
    public async Task<SignInFindings?> RunAsync(CancellationToken cancellationToken)
    {
        if (!signIn.IsAvailable)
        {
            return null;
        }

        SignInOrganisation organisation;
        try
        {
            organisation = await signIn.InspectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.IO.IOException or System.Text.Json.JsonException && !cancellationToken.IsCancellationRequested)
        {
            LogUnreadable(logger, exception.GetType().Name);
            return null;
        }

        var records = await applications.SignInRecordsAsync(cancellationToken).ConfigureAwait(false);
        var byProject = records.ToLookup(static r => r.ProjectId, StringComparer.Ordinal);
        var present = organisation.Projects.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var orphans = new List<string>();
        var leftovers = new List<string>();
        foreach (var id in organisation.Projects.Select(static p => p.Id))
        {
            var owners = byProject[id].ToList();
            if (owners.Count == 0)
            {
                orphans.Add(id);
            }
            else if (owners.All(static o => o.Removed && o.ClientDeleted))
            {
                leftovers.Add(id);
            }

        }

        var missing = records.Where(r => !r.Removed && !present.Contains(r.ProjectId)).Select(static r => r.ApplicationId).ToList();
        var strangers = organisation.UserNames.Where(static n => n != MachineUser).Concat(organisation.MemberUserIds.Count > 1 ? ["members:" + organisation.MemberUserIds.Count] : []).ToList();
        var findings = new SignInFindings(orphans, leftovers, missing, strangers);
        Report(findings);
        return findings;
    }

    private void Report(SignInFindings findings)
    {
        if (findings.Orphans.Count > 0)
        {
            FindingsCounter.Add(findings.Orphans.Count, new KeyValuePair<string, object?>("kind", "orphan"));
            LogOrphans(logger, findings.Orphans.Count);
        }

        if (findings.Leftovers.Count > 0)
        {
            FindingsCounter.Add(findings.Leftovers.Count, new KeyValuePair<string, object?>("kind", "leftover"));
            LogLeftovers(logger, findings.Leftovers.Count);
        }

        if (findings.Missing.Count > 0)
        {
            FindingsCounter.Add(findings.Missing.Count, new KeyValuePair<string, object?>("kind", "missing"));
            LogMissing(logger, findings.Missing.Count);
        }

        if (findings.Strangers.Count > 0)
        {
            FindingsCounter.Add(findings.Strangers.Count, new KeyValuePair<string, object?>("kind", "stranger"));
            LogStrangers(logger, findings.Strangers.Count);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ALERT: {Count} project(s) in the customers' organisation belong to no application")]
    private static partial void LogOrphans(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "ALERT: {Count} project(s) of removed applications are still at the identity provider although their deletion was recorded")]
    private static partial void LogLeftovers(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} application(s) have no project at the identity provider; the upkeep makes them again")]
    private static partial void LogMissing(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "ALERT: the customers' organisation holds {Count} user(s) or member(s) besides its machine user; it must hold nobody else")]
    private static partial void LogStrangers(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The customers' organisation could not be read ({Error})")]
    private static partial void LogUnreadable(ILogger logger, string error);
}

/// <summary>Every 5 minutes: compares the customers' organisation at the identity provider with the records (C5).</summary>
public sealed class SignInReconcileJob(SignInReconciler reconciler) : IJob
{
    /// <summary>The name in the manifest.</summary>
    public const string Name = "Applications.SignIn.Reconcile";

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken) => _ = await reconciler.RunAsync(cancellationToken).ConfigureAwait(false);
}
