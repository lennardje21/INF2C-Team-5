using CargoHub.Api.Authentication;
using Microsoft.Extensions.Options;

namespace CargoHub.Api.RateLimiting;

// Limits the number of requests per endpoint per API key (NFR-4). Runs after
// ApiKeyMiddleware, so only requests with a valid key that may use the endpoint get a
// counter; everything else has already been answered with 401 or 403. Above the limit the
// answer is 429 "rate limited" with a Retry-After header: the seconds until the window ends.
public sealed class RateLimitMiddleware(
    RequestDelegate next,
    IOptions<RateLimitOptions> options,
    ILogger<RateLimitMiddleware> logger)
{
    public const string Title = "rate limited";

    public async Task InvokeAsync(HttpContext context, RateLimitService rateLimits)
    {
        var settings = options.Value;
        // ApiKeyMiddleware only sets the user for a controller request with a valid key.
        if (!settings.Enabled ||
            context.Items[typeof(ApiUser)] is not ApiUser user ||
            ApiKeyMiddleware.GetResource(context.Request.Path) is not { } endpoint)
        {
            await next(context);
            return;
        }

        var apiKey = context.Request.Headers[ApiKeyMiddleware.HeaderName].ToString();
        var result = await rateLimits.HitAsync(
            ApiUsersService.Hash(apiKey), endpoint, settings.For(endpoint), context.RequestAborted);

        if (!result.Allowed)
        {
            // Whole seconds, rounded up, so a client that waits exactly this long is in the next window.
            var retryAfter = Math.Max(1, (int)Math.Ceiling(result.RetryAfter.TotalSeconds));
            logger.LogWarning("{App} rate limited on {Endpoint}: {Count} of {Limit} requests, retry after {RetryAfter}s",
                user.App, endpoint, result.Count, result.Limit, retryAfter);
            context.Response.Headers.RetryAfter = retryAfter.ToString();
            await Errors.ApiProblemDetails.WriteAsync(context, StatusCodes.Status429TooManyRequests, Title);
            return;
        }

        await next(context);
    }
}
