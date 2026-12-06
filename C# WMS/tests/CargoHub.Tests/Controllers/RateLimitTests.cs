using System.Net;
using System.Text.Json;
using CargoHub.Api.Authentication;
using CargoHub.Api.Data;
using CargoHub.Api.RateLimiting;
using CargoHub.Tests.Fixtures;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ManualTime = CargoHub.Tests.Unit.SlowRequestNotifierTests.ManualTime;

namespace CargoHub.Tests.Controllers;

// Rate limiting (NFR-4) against the real MySQL of the shared fixture. The fixture's own API runs
// with rate limiting off, so every test here starts its own API with it on and a low limit. The
// rate limiter gets a clock the test moves itself, so a test never waits for a window to end.
// Every test creates its own API keys, so the counters of different tests never mix.
[Collection("Api")]
public sealed class RateLimitTests(ApiFixture fixture) : IAsyncLifetime
{
    private const int Limit = 3;
    private const string LimitedPath = "/api/v2/warehouses";
    private const string OtherPath = "/api/v2/locations";

    // 20 seconds into a 60-second window, so 40 seconds remain. In the future, so the cleanup
    // job of an API started here (which uses the real clock) never deletes these windows.
    private static readonly DateTimeOffset WindowStart = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly ManualTime time = new(WindowStart.AddSeconds(20));
    private readonly List<WebApplicationFactory<Program>> apis = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var api in apis)
            await api.DisposeAsync();
    }

    [Fact]
    public async Task UnderTheLimit_ReturnsOk()
    {
        using var client = CreateClient(await CreateApiKeyAsync());

        for (var i = 0; i < Limit; i++)
        {
            using var response = await client.GetAsync(LimitedPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task AboveTheLimit_Returns429RateLimitedWithRetryAfter()
    {
        using var client = CreateClient(await CreateApiKeyAsync());
        await UseUpLimitAsync(client);

        using var response = await client.GetAsync(LimitedPath);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        // The seconds until the end of the window: 20 seconds in, 40 left.
        Assert.Equal("40", Assert.Single(response.Headers.GetValues("Retry-After")));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("rate limited", json.RootElement.GetProperty("title").GetString());
        Assert.Equal(429, json.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task AboveTheLimit_KeepsReturning429UntilTheWindowEnds()
    {
        using var client = CreateClient(await CreateApiKeyAsync());
        await UseUpLimitAsync(client);

        time.Now = WindowStart.AddSeconds(59);
        using var lastSecond = await client.GetAsync(LimitedPath);

        Assert.Equal(HttpStatusCode.TooManyRequests, lastSecond.StatusCode);
        Assert.Equal("1", Assert.Single(lastSecond.Headers.GetValues("Retry-After")));
    }

    [Fact]
    public async Task AfterTheWindow_ReturnsOkAgain()
    {
        using var client = CreateClient(await CreateApiKeyAsync());
        await UseUpLimitAsync(client);
        using (var limited = await client.GetAsync(LimitedPath))
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        time.Now = WindowStart.AddSeconds(60);

        // The full limit is available again in the new window.
        await UseUpLimitAsync(client);
        using var response = await client.GetAsync(LimitedPath);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task EachApiKey_HasItsOwnCounter()
    {
        using var first = CreateClient(await CreateApiKeyAsync());
        using var second = CreateClient(await CreateApiKeyAsync());
        await UseUpLimitAsync(first);

        using var response = await second.GetAsync(LimitedPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task EachEndpoint_HasItsOwnCounter()
    {
        using var client = CreateClient(await CreateApiKeyAsync());
        await UseUpLimitAsync(client);

        using var response = await client.GetAsync(OtherPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TheCounterIsPerEndpoint_NotPerUrl()
    {
        using var client = CreateClient(await CreateApiKeyAsync());
        for (var i = 1; i <= Limit; i++)
        {
            using var detail = await client.GetAsync($"{LimitedPath}/{i}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }

        // /warehouses/1, /2 and /3 used up the limit of the warehouses endpoint.
        using var response = await client.GetAsync(LimitedPath);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task InvalidApiKey_Returns401AndGetsNoCounter()
    {
        const string invalidKey = "rate-limit-invalid-key";
        using var client = CreateClient(invalidKey);

        for (var i = 0; i < Limit + 2; i++)
        {
            using var response = await client.GetAsync(LimitedPath);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(0, await CountRowsAsync(invalidKey));
    }

    [Fact]
    public async Task ForbiddenRequests_DoNotCount()
    {
        var apiKey = await CreateApiKeyAsync();
        using var client = CreateClient(apiKey);

        // The key may only read, so creating answers 403 before the rate limiter is reached.
        for (var i = 0; i < Limit + 2; i++)
        {
            using var forbidden = await client.PostAsync(LimitedPath, null);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        Assert.Equal(0, await CountRowsAsync(apiKey));
        using var response = await client.GetAsync(LimitedPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TheCounterIsStoredInMySql_PerKeyEndpointAndWindow()
    {
        var apiKey = await CreateApiKeyAsync();
        using var client = CreateClient(apiKey);
        await UseUpLimitAsync(client);
        using (await client.GetAsync(LimitedPath)) { }

        var count = await fixture.QueryIntAsync("""
            SELECT `count` FROM `rate_limit`
            WHERE `api_key` = SHA2(@key, 256) AND `endpoint` = 'warehouses' AND `window_start` = @windowStart
            """, ("@key", apiKey), ("@windowStart", WindowStart.UtcDateTime));

        // Requests above the limit are counted too.
        Assert.Equal(Limit + 1, count);
        Assert.Equal(1, await CountRowsAsync(apiKey));
    }

    [Fact]
    public async Task TwoApiInstances_ShareOneCounter()
    {
        // Like api-a and api-b: two APIs on the same database.
        var apiKey = await CreateApiKeyAsync();
        using var apiA = CreateClient(apiKey);
        using var apiB = CreateClient(apiKey, StartApi());

        for (var i = 0; i < Limit; i++)
        {
            using var response = await (i % 2 == 0 ? apiA : apiB).GetAsync(LimitedPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var onA = await apiA.GetAsync(LimitedPath);
        using var onB = await apiB.GetAsync(LimitedPath);
        Assert.Equal(HttpStatusCode.TooManyRequests, onA.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, onB.StatusCode);
    }

    [Fact]
    public async Task ParallelRequestsOnTwoInstances_LetExactlyTheLimitThrough()
    {
        var apiKey = await CreateApiKeyAsync();
        using var apiA = CreateClient(apiKey);
        using var apiB = CreateClient(apiKey, StartApi());

        var responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => (i % 2 == 0 ? apiA : apiB).GetAsync(LimitedPath)));
        var statuses = responses.Select(response => response.StatusCode).ToList();
        foreach (var response in responses)
            response.Dispose();

        Assert.Equal(Limit, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(20 - Limit, statuses.Count(status => status == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Cleanup_DeletesOnlyWindowsOlderThanTheConfiguredHours()
    {
        var apiKey = await CreateApiKeyAsync();
        var now = WindowStart.UtcDateTime;
        foreach (var hoursAgo in new[] { 48, 25, 23, 0 })
        {
            await fixture.ExecuteAsync("""
                INSERT INTO `rate_limit` (`api_key`, `endpoint`, `window_start`, `count`)
                VALUES (SHA2(@key, 256), 'warehouses', @windowStart, 1)
                """, ("@key", apiKey), ("@windowStart", now.AddHours(-hoursAgo)));
        }

        var factory = new MySqlConnectionFactory(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:CargoHub"] = fixture.ConnectionString })
            .Build());
        var worker = new RateLimitCleanupWorker(
            new RateLimitService(factory, time),
            Options.Create(new RateLimitOptions { CleanupAfterHours = 24 }),
            new ManualTime(WindowStart),
            NullLogger<RateLimitCleanupWorker>.Instance);

        await worker.RunCleanupAsync(CancellationToken.None);

        // The windows of 48 and 25 hours ago are gone; 23 hours ago and now are kept.
        Assert.Equal(2, await CountRowsAsync(apiKey));
    }

    // Sends exactly the limit and checks that all of it is allowed.
    private static async Task UseUpLimitAsync(HttpClient client)
    {
        for (var i = 0; i < Limit; i++)
        {
            using var response = await client.GetAsync(LimitedPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private HttpClient CreateClient(string apiKey, WebApplicationFactory<Program>? api = null)
    {
        var client = (api ?? apis.FirstOrDefault() ?? StartApi()).CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, apiKey);
        return client;
    }

    // An API on the fixture's database with rate limiting on: warehouses and locations get a
    // limit of 3 per 60 seconds. Both instances of a test use the same clock.
    private WebApplicationFactory<Program> StartApi()
    {
        var api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CargoHub"] = fixture.ConnectionString,
                    ["BlockadeDetection:Enabled"] = "false",
                    ["RateLimiting:Enabled"] = "true",
                    ["RateLimiting:Endpoints:warehouses:Limit"] = Limit.ToString(),
                    ["RateLimiting:Endpoints:warehouses:WindowSeconds"] = "60",
                    ["RateLimiting:Endpoints:locations:Limit"] = Limit.ToString(),
                    ["RateLimiting:Endpoints:locations:WindowSeconds"] = "60"
                }));
            builder.ConfigureTestServices(services => services.AddSingleton(provider =>
                new RateLimitService(provider.GetRequiredService<MySqlConnectionFactory>(), time)));
        });
        apis.Add(api);
        return api;
    }

    // A new account of warehouse 1 that may read warehouses and locations, with its own key.
    private async Task<string> CreateApiKeyAsync()
    {
        var apiKey = ApiUsersService.GenerateKey();
        var email = $"rate-limit-{Guid.NewGuid():N}@cargohub.nl";
        await fixture.ExecuteAsync("""
            INSERT INTO `account` (`role`, `name`, `email`, `warehouse_id`, `app`, `api_key_hash`, `created_at`, `updated_at`)
            VALUES ('user', 'Rate Limit Tests', @email, 1, 'rate-limit-tests', SHA2(@key, 256), UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))
            """, ("@email", email), ("@key", apiKey));
        await fixture.ExecuteAsync("""
            INSERT INTO `account_endpoint` (`account_id`, `resource`)
            SELECT `id`, r.`resource` FROM `account`
            CROSS JOIN (SELECT 'warehouses' AS `resource` UNION ALL SELECT 'locations') r
            WHERE `email` = @email
            """, ("@email", email));
        await fixture.ExecuteAsync("""
            INSERT INTO `account_permission` (`account_id`, `resource`, `method`, `allowed`)
            SELECT `account_id`, `resource`, 'get', 1 FROM `account_endpoint`
            WHERE `account_id` = (SELECT `id` FROM `account` WHERE `email` = @email)
            """, ("@email", email));
        return apiKey;
    }

    private Task<int> CountRowsAsync(string apiKey) => fixture.QueryIntAsync(
        "SELECT COUNT(*) FROM `rate_limit` WHERE `api_key` = SHA2(@key, 256)", ("@key", apiKey));
}
