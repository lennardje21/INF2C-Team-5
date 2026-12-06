using CargoHub.Api.Authentication;
using CargoHub.Api.Data;
using CargoHub.Api.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CargoHub.Tests.Unit;

// The cases where the rate limiter must let a request through without counting it. The service
// has no connection string, so any accidental database access fails the test.
public sealed class RateLimitMiddlewareTests
{
    [Fact]
    public async Task RequestWithoutValidatedUser_PassesWithoutCounting()
    {
        // ApiKeyMiddleware only sets the user for a valid key, so this is also the path of
        // requests that are not API calls (health, docs).
        var context = CreateContext("/api/v2/orders", user: null);

        var nextCalled = await InvokeAsync(context, new RateLimitOptions());

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task RateLimitingSwitchedOff_PassesWithoutCounting()
    {
        var context = CreateContext("/api/v2/orders", CreateUser());

        var nextCalled = await InvokeAsync(context, new RateLimitOptions { Enabled = false });

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task PathWithoutEndpoint_PassesWithoutCounting()
    {
        var context = CreateContext("/api/v2", CreateUser());

        var nextCalled = await InvokeAsync(context, new RateLimitOptions());

        Assert.True(nextCalled);
    }

    private static async Task<bool> InvokeAsync(HttpContext context, RateLimitOptions options)
    {
        var nextCalled = false;
        var middleware = new RateLimitMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, Options.Create(options), NullLogger<RateLimitMiddleware>.Instance);
        var service = new RateLimitService(
            new MySqlConnectionFactory(new ConfigurationBuilder().Build()), TimeProvider.System);

        await middleware.InvokeAsync(context, service);
        return nextCalled;
    }

    private static DefaultHttpContext CreateContext(string path, ApiUser? user)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Headers[ApiKeyMiddleware.HeaderName] = "some-key";
        if (user is not null)
            context.Items[typeof(ApiUser)] = user;
        return context;
    }

    private static ApiUser CreateUser() =>
        new(1, AccountRoles.User, 1, "tests", new HashSet<(string, string)> { ("orders", "get") });
}
