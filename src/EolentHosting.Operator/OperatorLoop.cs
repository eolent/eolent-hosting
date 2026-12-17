using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Databases;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Work;

namespace EolentHosting.Operator;

/// <summary>The settings of the process (PRD, T13). The credential is not one of them: it is read from the variable that <see cref="CredentialVariable"/> names, and never written anywhere.</summary>
public sealed record OperatorSettings
{
    /// <summary>The Console's address.</summary>
    public required Uri ConsoleUrl { get; init; }

    /// <summary>The server's name, as the Console knows it.</summary>
    public string Server { get; init; } = "main";

    /// <summary>The folder for the work of a task.</summary>
    public string WorkFolder { get; init; } = "work";

    /// <summary>The name of the environment variable that holds the credential.</summary>
    public string CredentialVariable { get; init; } = "OPERATOR_CREDENTIAL";

    /// <summary>How often a running task sends its heartbeat (T5).</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How often the report is sent (T10).</summary>
    public TimeSpan ReportInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long observing, measuring and reporting may take in all. A slow engine must not hold the heartbeat of a running task (T5).</summary>
    public TimeSpan ReportTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait when there was no work.</summary>
    public TimeSpan IdleInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a result is sent again: a task without a heartbeat for 2 minutes is lost (T5).</summary>
    public TimeSpan GiveUpResultAfter { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The first and the longest wait when the Console cannot be reached.</summary>
    public (TimeSpan First, TimeSpan Longest) Waits { get; init; } = (TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));
}

/// <summary>
/// The process (PRD, T13): one loop claims a task, starts it in a worker and, for as long as the worker runs, keeps sending the heartbeat and the report; so a long build is not taken for lost and a cancel is seen at once.
/// When the Console cannot be reached it waits and tries again.
/// </summary>
public sealed class OperatorLoop(ConsoleClient console, TaskRunner runner, IEngine engine, ServerMemory memory, OperatorSettings settings, TimeProvider time, Action<string> log, IDatabases? databases = null)
{
    /// <summary>Runs until <paramref name="stop"/>. A task that is under way then is cancelled and not reported: its outcome is unknown to the Console (T6).</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        var backoff = new Backoff(settings.Waits.First, settings.Waits.Longest);
        var nextReport = time.GetUtcNow();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                nextReport = await ReportIfDueAsync(nextReport, stop).ConfigureAwait(false);
                var claimed = await console.ClaimAsync(settings.Server, stop).ConfigureAwait(false);
                backoff.Reset();
                if (claimed is null)
                {
                    await Task.Delay(settings.IdleInterval, time, stop).ConfigureAwait(false);
                    continue;
                }

                nextReport = await WorkAsync(claimed, nextReport, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (ConsoleUnavailableException)
            {
                var wait = backoff.Next();
                log($"The Console is not available; waiting {wait.TotalSeconds:0} s.");
                await Task.Delay(wait, time, stop).ConfigureAwait(false);
            }
            catch (ConsoleRefusedException refusal)
            {
                // A wrong credential or a wrong address: waiting is all that helps.
                var wait = backoff.Next();
                log($"The Console refused the call ({(int)refusal.Status}); waiting {wait.TotalSeconds:0} s.");
                await Task.Delay(wait, time, stop).ConfigureAwait(false);
            }
        }
    }

    private async Task<DateTimeOffset> WorkAsync(ClaimedTask claimed, DateTimeOffset nextReport, CancellationToken stop)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var worker = Task.Run(() => runner.RunAsync(claimed, cancel.Token), CancellationToken.None);
        var cancelRequested = false;
        var abandoned = false;
        while (!worker.IsCompleted)
        {
            // Not stopped by the heartbeat's own delay: the worker's end wakes the loop.
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var delay = Task.Delay(settings.HeartbeatInterval, time, wake.Token);
            _ = await Task.WhenAny(worker, delay).ConfigureAwait(false);
            await wake.CancelAsync().ConfigureAwait(false);
            if (worker.IsCompleted)
            {
                break;
            }

            if (stop.IsCancellationRequested)
            {
                await cancel.CancelAsync().ConfigureAwait(false);
                abandoned = true;
                break;
            }

            try
            {
                var answer = await console.HeartbeatAsync(claimed.TaskId, new TaskHeartbeat(claimed.ClaimToken), stop).ConfigureAwait(false);
                if (answer.CancelRequested && !cancelRequested)
                {
                    cancelRequested = true;
                    await cancel.CancelAsync().ConfigureAwait(false);
                }
            }
            catch (ConsoleUnavailableException)
            {
                log("A heartbeat could not be sent.");
            }
            catch (ConsoleRefusedException)
            {
                // The task is lost or ended: its result would be refused.
                log("The Console does not accept the task any more; it is abandoned.");
                await cancel.CancelAsync().ConfigureAwait(false);
                abandoned = true;
                break;
            }

            nextReport = await ReportIfDueAsync(nextReport, stop).ConfigureAwait(false);
        }

        var outcome = await worker.ConfigureAwait(false);
        if (abandoned || stop.IsCancellationRequested)
        {
            return nextReport;
        }

        // Cancelled by the Console: what it asked for is what is reported, unless the task had ended already.
        if (cancelRequested && outcome.Outcome != "Succeeded")
        {
            outcome = new TaskOutcome("Cancelled");
        }

        await SendResultAsync(claimed, outcome, stop).ConfigureAwait(false);
        return nextReport;
    }

    private async Task SendResultAsync(ClaimedTask claimed, TaskOutcome outcome, CancellationToken stop)
    {
        var report = new TaskReport(claimed.ClaimToken, outcome.Outcome, outcome.FailureCode, outcome.LogTail, outcome.Result);
        var giveUp = time.GetUtcNow() + settings.GiveUpResultAfter;
        var backoff = new Backoff(settings.Waits.First, settings.Waits.Longest);
        while (true)
        {
            try
            {
                await console.ReportResultAsync(claimed.TaskId, report, stop).ConfigureAwait(false);
                return;
            }
            catch (ConsoleUnavailableException) when (time.GetUtcNow() < giveUp)
            {
                await Task.Delay(backoff.Next(), time, stop).ConfigureAwait(false);
            }
            catch (ConsoleUnavailableException)
            {
                log("The result of a task could not be sent; the Console will take the task for lost.");
                return;
            }
            catch (ConsoleRefusedException refusal)
            {
                // Refused for good: the task was lost or ended before. Repeating it would not change that.
                log($"The result of a task was refused ({(int)refusal.Status}).");
                return;
            }
        }
    }

    private async Task<long?> SizeOrNullAsync(ReportedApplication one, CancellationToken stop)
    {
        if (one.Application is null || databases is null)
        {
            return null;
        }

        try
        {
            return await databases.SizeAsync(one.Application, stop).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // One database that cannot be measured must not keep the report of the others from the Console.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            log($"The size of the database of {one.Application} could not be read: {exception.GetType().Name}.");
            return null;
        }
    }

    private readonly Dictionary<string, bool> _switched = new(StringComparer.Ordinal);

    // T15: what the Console names is read-only, every other application is writable; a database whose state already is the wanted one is not touched.
    private async Task KeepWithinLimitsAsync(IReadOnlyList<ReportedApplication> applications, ServerReportAnswer answer, CancellationToken stop)
    {
        if (databases is null)
        {
            return;
        }

        var over = (answer.ReadOnly ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var one in applications)
        {
            var slug = one.Application ?? string.Empty;
            var wanted = over.Contains(slug);
            if (_switched.TryGetValue(slug, out var last) && last == wanted)
            {
                // Already set by this process: the database is not asked again on every report.
                continue;
            }

            try
            {
                if (await databases.SetReadOnlyAsync(slug, wanted, stop).ConfigureAwait(false))
                {
                    log(wanted ? $"The database of {slug} is read-only: it is over its limit." : $"The database of {slug} is writable again.");
                }

                _switched[slug] = wanted;
            }
#pragma warning disable CA1031 // One database that cannot be switched must not keep the others from it; the next report tries again.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                log($"The database of {slug} could not be switched: {exception.GetType().Name}.");
            }
        }
    }

    private async Task<DateTimeOffset> ReportIfDueAsync(DateTimeOffset nextReport, CancellationToken stop)
    {
        var now = time.GetUtcNow();
        if (now < nextReport)
        {
            return nextReport;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(settings.ReportTimeout);
        try
        {
            var observed = await engine.ObserveAsync(deadline.Token).ConfigureAwait(false);
            var (total, free) = memory.Read();
            var applications = observed.Applications;
            if (databases is not null)
            {
                // A size that cannot be read keeps what the engine reported for that one application; the others are not lost with it.
                applications = [.. await Task.WhenAll(applications.Select(async one => one with { DatabaseBytes = await SizeOrNullAsync(one, deadline.Token).ConfigureAwait(false) ?? one.DatabaseBytes })).ConfigureAwait(false)];
            }

            var answer = await console.ReportAsync(new ServerReportRequest(settings.Server, now, total, free, observed.LimitsMegabytes, applications), deadline.Token).ConfigureAwait(false);
            await KeepWithinLimitsAsync(applications, answer, deadline.Token).ConfigureAwait(false);
        }
        catch (ConsoleUnavailableException)
        {
            log("The report could not be sent.");
        }
        catch (ConsoleRefusedException refusal)
        {
            log($"The report was refused ({(int)refusal.Status}).");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            log("Observing what runs did not finish in time.");
        }
#pragma warning disable CA1031 // An engine that cannot say what runs must not stop the work; the next report tries again.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            log($"What runs could not be observed: {exception.GetType().Name}.");
        }

        return now + settings.ReportInterval;
    }
}
