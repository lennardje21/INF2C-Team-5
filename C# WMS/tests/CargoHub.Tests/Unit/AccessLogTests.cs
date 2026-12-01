using CargoHub.Api.Auditing;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CargoHub.Tests.Unit;

// NFR-3.1: one JSON line per request in access-dd-mm-yyyy.log, only ever appended.
public sealed class AccessLogTests : IDisposable
{
    private readonly string directory = PerformanceLogTests.NewTempDirectory();

    internal static AccessLog CreateLog(string directory) =>
        new(Options.Create(new AccessLogOptions { LogDirectory = directory }),
            new HostingEnvironment { ContentRootPath = directory },
            NullLogger<AccessLog>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    [Theory]
    [InlineData(2026, 11, 10, "access-10-11-2026.log")]
    [InlineData(2026, 1, 5, "access-05-01-2026.log")]
    public void FileName_IsAccessDayMonthYear(int year, int month, int day, string expected)
    {
        Assert.Equal(expected, AccessLog.FileName(new DateOnly(year, month, day)));
    }

    [Fact]
    public async Task Add_WritesOneJsonLinePerRequestToTheFileOfThatDay()
    {
        var log = CreateLog(directory);
        await log.StartAsync(CancellationToken.None);

        log.Add(new AccessEntry("/api/v2/items/5", "GET", 7, "admin", 200, "2026-11-10T14:30:00"));
        log.Add(new AccessEntry("/api/v2/items", "GET", null, null, 401, "2026-11-10T23:59:59"));
        log.Add(new AccessEntry("/api/v2/orders", "POST", 8, "user", 403, "2026-11-11T00:00:00"));
        await log.StopAsync(CancellationToken.None);

        var own = Path.Combine(directory, Environment.MachineName);
        Assert.Equal(
            [
                """{"endpoint":"/api/v2/items/5","method":"GET","account":7,"role":"admin","status_code":200,"timestamp":"2026-11-10T14:30:00"}""",
                """{"endpoint":"/api/v2/items","method":"GET","account":null,"role":null,"status_code":401,"timestamp":"2026-11-10T23:59:59"}""",
            ],
            await File.ReadAllLinesAsync(Path.Combine(own, "access-10-11-2026.log")));
        Assert.Equal(
            ["""{"endpoint":"/api/v2/orders","method":"POST","account":8,"role":"user","status_code":403,"timestamp":"2026-11-11T00:00:00"}"""],
            await File.ReadAllLinesAsync(Path.Combine(own, "access-11-11-2026.log")));
    }

    [Fact]
    public async Task Add_AppendsToAnExistingFileWithoutChangingIt()
    {
        var own = Path.Combine(directory, Environment.MachineName);
        Directory.CreateDirectory(own);
        const string existing =
            """{"endpoint":"/old","method":"GET","account":1,"role":"root","status_code":200,"timestamp":"2026-11-10T08:00:00"}""";
        await File.WriteAllLinesAsync(Path.Combine(own, "access-10-11-2026.log"), [existing]);
        var log = CreateLog(directory);
        await log.StartAsync(CancellationToken.None);

        log.Add(new AccessEntry("/new", "GET", 2, "admin", 200, "2026-11-10T09:00:00"));
        await log.StopAsync(CancellationToken.None);

        var lines = await File.ReadAllLinesAsync(Path.Combine(own, "access-10-11-2026.log"));
        Assert.Equal(2, lines.Length);
        Assert.Equal(existing, lines[0]);
    }

    [Fact]
    public async Task ReadAsync_RoundTripsAnEntryWithoutAccount()
    {
        var log = CreateLog(directory);
        await log.StartAsync(CancellationToken.None);
        log.Add(new AccessEntry("/api/v2/items", "GET", null, null, 401, "2026-11-10T10:00:00"));
        await log.StopAsync(CancellationToken.None);

        var entry = Assert.Single(await log.ReadAsync(
            new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 10), CancellationToken.None));

        Assert.Null(entry.Account);
        Assert.Null(entry.Role);
        Assert.Equal(401, entry.StatusCode);
    }
}
