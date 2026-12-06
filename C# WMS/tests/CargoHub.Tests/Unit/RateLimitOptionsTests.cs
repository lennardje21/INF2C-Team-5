using System.ComponentModel.DataAnnotations;
using CargoHub.Api.Authentication;
using CargoHub.Api.RateLimiting;
using Microsoft.Extensions.Configuration;

namespace CargoHub.Tests.Unit;

public sealed class RateLimitOptionsTests
{
    [Fact]
    public void For_ReturnsTheLimitOfTheEndpoint()
    {
        var orders = new RateLimitRule { Limit = 5, WindowSeconds = 10 };
        var options = new RateLimitOptions { Endpoints = { ["orders"] = orders } };

        Assert.Same(orders, options.For("orders"));
    }

    [Fact]
    public void For_UnlistedEndpoint_ReturnsTheDefault()
    {
        var options = new RateLimitOptions { Endpoints = { ["orders"] = new RateLimitRule() } };

        Assert.Same(options.Default, options.For("shipments"));
    }

    [Fact]
    public void Defaults_AreValid()
    {
        Assert.Empty(Validate(new RateLimitOptions()));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(10, 0)]
    [InlineData(10, RateLimitOptions.MaxWindowSeconds + 1)]
    public void InvalidEndpointLimit_IsRejected(int limit, int windowSeconds)
    {
        var options = new RateLimitOptions
        {
            Endpoints = { ["orders"] = new RateLimitRule { Limit = limit, WindowSeconds = windowSeconds } }
        };

        // A window above one day is also longer than the cleanup time, which gives a second error.
        Assert.Contains(Validate(options), error => error.StartsWith("RateLimiting:Endpoints:orders"));
    }

    [Fact]
    public void InvalidDefaultLimit_IsRejected()
    {
        var options = new RateLimitOptions { Default = new RateLimitRule { Limit = 0 } };

        var error = Assert.Single(Validate(options));
        Assert.Contains("RateLimiting:Default:Limit", error);
    }

    [Fact]
    public void CleanupThatCouldDeleteARunningWindow_IsRejected()
    {
        // A window of a whole day may not be deleted after 24 hours: it could still be running.
        var options = new RateLimitOptions
        {
            CleanupAfterHours = 24,
            Endpoints = { ["orders"] = new RateLimitRule { WindowSeconds = RateLimitOptions.MaxWindowSeconds } }
        };

        var error = Assert.Single(Validate(options));
        Assert.Contains("CleanupAfterHours", error);
    }

    [Fact]
    public void AppSettings_GivesEveryEndpointAValidLimit()
    {
        var options = LoadAppSettings();

        Assert.True(options.Enabled);
        Assert.Empty(Validate(options));
        foreach (var endpoint in ApiResources.All.Concat(["accounts", "metrics", "blockade-settings"]))
            Assert.True(options.Endpoints.ContainsKey(endpoint), $"No limit for {endpoint}.");
    }

    [Fact]
    public void AppSettings_IsStricterForAccountsMetricsAndBlockadeSettings()
    {
        var options = LoadAppSettings();

        var dataLimit = options.Endpoints["orders"].Limit;
        Assert.True(options.Endpoints["accounts"].Limit < dataLimit);
        Assert.True(options.Endpoints["metrics"].Limit < dataLimit);
        Assert.True(options.Endpoints["blockade-settings"].Limit < dataLimit);
    }

    private static List<string> Validate(RateLimitOptions options) =>
        options.Validate(new ValidationContext(options)).Select(result => result.ErrorMessage!).ToList();

    // The RateLimiting section of the API's own appsettings.json.
    private static RateLimitOptions LoadAppSettings()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "CargoHub.Api", "appsettings.json");
            if (File.Exists(path))
            {
                return new ConfigurationBuilder().AddJsonFile(path).Build()
                    .GetSection(RateLimitOptions.SectionName).Get<RateLimitOptions>()!;
            }
        }
        throw new FileNotFoundException("Could not find src/CargoHub.Api/appsettings.json.");
    }
}
