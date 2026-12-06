using CargoHub.Api.Data;

namespace CargoHub.Api.RateLimiting;

// The outcome of counting one request. Allowed is false above the limit (429), Count is the
// number of requests in this window including this one, and RetryAfter is the time until the
// window ends and the counter starts again.
public sealed record RateLimitResult(bool Allowed, long Count, int Limit, TimeSpan RetryAfter);

// Fixed-window rate limiting (NFR-4). The counters are in the rate_limit table in MySQL, so
// api-a and api-b share them.
public sealed class RateLimitService(MySqlConnectionFactory factory, TimeProvider timeProvider)
{
    // Counts one request of this key on this endpoint and says whether it is within the limit.
    // apiKeyHash is the SHA-256 hash of the key (ApiUsersService.Hash); the key itself is
    // never stored.
    public async Task<RateLimitResult> HitAsync(
        string apiKeyHash, string endpoint, RateLimitRule rule, CancellationToken cancellationToken = default)
    {
        // Windows are aligned to the clock: with 60 seconds every window starts at a whole minute.
        var now = timeProvider.GetUtcNow();
        var windowTicks = TimeSpan.FromSeconds(rule.WindowSeconds).Ticks;
        var windowStart = new DateTime(now.UtcTicks - now.UtcTicks % windowTicks, DateTimeKind.Utc);
        var windowEnd = windowStart.AddTicks(windowTicks);

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // One atomic statement creates the row or adds one to it, so two requests at the same
        // time (also on different containers) can never both read the same count. With
        // LAST_INSERT_ID(x) MySQL remembers x for this connection, which gives back the new
        // count of this very request without a second read that another request could
        // overtake.
        command.CommandText = """
            INSERT INTO `rate_limit` (`api_key`, `endpoint`, `window_start`, `count`)
            VALUES (@apiKey, @endpoint, @windowStart, LAST_INSERT_ID(1))
            ON DUPLICATE KEY UPDATE `count` = LAST_INSERT_ID(`count` + 1);
            SELECT LAST_INSERT_ID();
            """;
        command.Parameters.AddWithValue("@apiKey", apiKeyHash);
        command.Parameters.AddWithValue("@endpoint", endpoint);
        command.Parameters.AddWithValue("@windowStart", windowStart);
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));

        return new RateLimitResult(count <= rule.Limit, count, rule.Limit, windowEnd - now.UtcDateTime);
    }

    // Deletes the windows that ended before the cutoff and returns how many rows went.
    public async Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken cancellationToken = default)
    {
        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM `rate_limit` WHERE `window_start` < @cutoff";
        command.Parameters.AddWithValue("@cutoff", cutoff);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
