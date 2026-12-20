using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>Rechecks every account whenever the lists have changed (looked at every minute, loading is rare) and keeps the gauges of the open cases current.</summary>
internal sealed partial class ScreeningRechecker(ScreeningService screening, TimeProvider time, ILogger<ScreeningRechecker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await screening.RecheckAsync(stoppingToken);
                await screening.RefreshGaugesAsync(stoppingToken);
            }
#pragma warning disable CA1031 // A failed pass is tried again a minute later; the reason is logged without any data.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 15, Level = LogLevel.Error, Message = "screening_recheck_failed {Kind}")]
    private static partial void LogFailed(ILogger logger, string kind);
}
