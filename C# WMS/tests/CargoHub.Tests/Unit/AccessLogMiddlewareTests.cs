using CargoHub.Api.Auditing;
using CargoHub.Api.Authentication;
using Microsoft.AspNetCore.Http;
using static CargoHub.Tests.Unit.SlowRequestNotifierTests;

namespace CargoHub.Tests.Unit;

// NFR-3.1/3.2: every /api request gives exactly one line, with the account and role that
// ApiKeyMiddleware put in context.Items, or null when there was no valid key.
public sealed class AccessLogMiddlewareTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);

    private static readonly ApiUser Admin =
        new(42, AccountRoles.Admin, 1, "tests", new HashSet<(string, string)>());

    private readonly string directory = PerformanceLogTests.NewTempDirectory();

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    // Runs one request through the middleware and returns what ended up in the log.
    private async Task<List<AccessEntry>> RunAsync(string path, RequestDelegate next, string method = "GET")
    {
        var log = AccessLogTests.CreateLog(directory);
        var middleware = new AccessLogMiddleware(next, log, new ManualTime(Now));
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        await log.StartAsync(CancellationToken.None);
        try
        {
            await middleware.InvokeAsync(context);
        }
        finally
        {
            await log.StopAsync(CancellationToken.None);
        }
        return await log.ReadAsync(Today, Today, CancellationToken.None);
    }

    // What ApiKeyMiddleware does: set the caller (or not) and a status code.
    private static RequestDelegate Respond(int status, ApiUser? user) => context =>
    {
        if (user is not null)
            context.Items[typeof(ApiUser)] = user;
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    };

    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task LogsOneLineWithTheAccountAndRoleOfTheCaller(int status)
    {
        var entries = await RunAsync("/api/v2/items/5", Respond(status, Admin), "POST");

        var entry = Assert.Single(entries);
        Assert.Equal("/api/v2/items/5", entry.Endpoint);
        Assert.Equal("POST", entry.Method);
        Assert.Equal(42, entry.Account);
        Assert.Equal("admin", entry.Role);
        Assert.Equal(status, entry.StatusCode);
        Assert.Equal("2026-11-10T14:30:00", entry.Timestamp);
    }

    [Fact]
    public async Task RequestWithoutValidKey_IsLoggedWithAccountNull()
    {
        var entries = await RunAsync("/api/v2/items", Respond(401, user: null));

        var entry = Assert.Single(entries);
        Assert.Null(entry.Account);
        Assert.Null(entry.Role);
        Assert.Equal(401, entry.StatusCode);
    }

    [Fact]
    public async Task UnhandledException_IsLoggedAs500AndRethrown()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync("/api/v2/items", context =>
            {
                context.Items[typeof(ApiUser)] = Admin;
                throw new InvalidOperationException();
            }));

        var entry = Assert.Single(await AccessLogTests.CreateLog(directory)
            .ReadAsync(Today, Today, CancellationToken.None));
        Assert.Equal(500, entry.StatusCode);
        Assert.Equal(42, entry.Account);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/docs")]
    [InlineData("/apitest")]
    public async Task RequestsOutsideApi_AreNotLogged(string path)
    {
        var nextCalled = false;
        var entries = await RunAsync(path, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.True(nextCalled);
        Assert.Empty(entries);
    }
}
