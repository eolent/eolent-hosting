using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.SignUp;

/// <summary>Applies the blocked list to the existing accounts at start and whenever the list file has changed (checked every minute): an account from a country that has been added is held at once.</summary>
internal sealed partial class BlockedListRechecker(SignUpService signUps, TimeProvider time, ILogger<BlockedListRechecker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await signUps.RecheckBlockedAsync(stoppingToken);
            }
#pragma warning disable CA1031 // A failed pass is tried again a minute later; the reason is logged without data.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 13, Level = LogLevel.Error, Message = "blocked_list_recheck_failed {Kind}")]
    private static partial void LogFailed(ILogger logger, string kind);
}
