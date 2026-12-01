using Microsoft.Extensions.Options;

namespace Ledger.Api.Features.Outbox;

/// <summary>
/// Runs <see cref="OutboxDispatcher"/> in a loop: back-to-back while there is work, then every
/// <see cref="OutboxOptions.PollingInterval"/>. Polling keeps the design simple and robust (no message is ever
/// missed because a notification got lost); the cost is up to one polling interval of publish latency.
/// </summary>
internal sealed partial class OutboxDispatcherService(
    IServiceScopeFactory scopes,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.DispatcherEnabled)
        {
            LogDisabled(logger);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var claimed = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                claimed = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // e.g. the database is unavailable; keep the loop alive and try again after the interval.
                LogLoopFailed(logger, ex);
            }

            if (claimed == 0)
            {
                try
                {
                    await Task.Delay(options.Value.PollingInterval, clock, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox dispatcher is disabled on this instance")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox dispatch loop failed; retrying after the polling interval")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);
}
