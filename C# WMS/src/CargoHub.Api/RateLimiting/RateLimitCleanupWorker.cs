using Microsoft.Extensions.Options;

namespace CargoHub.Api.RateLimiting;

// Every row in rate_limit belongs to one window, so without cleanup the table keeps growing.
// Once an hour this deletes the windows older than RateLimiting:CleanupAfterHours. Both API
// containers run it; deleting the same old rows twice does no harm.
public sealed class RateLimitCleanupWorker(
    RateLimitService rateLimits,
    IOptions<RateLimitOptions> options,
    TimeProvider timeProvider,
    ILogger<RateLimitCleanupWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;

        try
        {
            using var timer = new PeriodicTimer(Interval, timeProvider);
            do
            {
                await RunCleanupAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // The app is shutting down.
        }
    }

    // One cleanup. An error is only logged, so the job keeps running and tries again later.
    public async Task RunCleanupAsync(CancellationToken cancellationToken)
    {
        try
        {
            var cutoff = timeProvider.GetUtcNow().UtcDateTime.AddHours(-options.Value.CleanupAfterHours);
            var deleted = await rateLimits.DeleteOlderThanAsync(cutoff, cancellationToken);
            if (deleted > 0)
                logger.LogInformation("Deleted {Count} old rate limit windows.", deleted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Rate limit cleanup failed; trying again in an hour.");
        }
    }
}
