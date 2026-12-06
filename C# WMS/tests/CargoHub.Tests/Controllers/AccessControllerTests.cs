using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CargoHub.Api.Auditing;
using CargoHub.Api.Authentication;
using CargoHub.Api.Controllers;
using CargoHub.Api.Models;
using CargoHub.Tests.Fixtures;
using CargoHub.Tests.Unit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CargoHub.Tests.Controllers;

// NFR-3: the access log written by the real pipeline, and GET /api/v2/access/audits.
// Every test has its own log folder and creates its own accounts below the fixture's
// superroot, so the tests do not depend on each other.
[Collection("Api")]
public sealed class AccessControllerTests(ApiFixture fixture) : IDisposable
{
    private const string Endpoint = "/api/v2/access/audits";
    private const string AccountsUrl = "/api/v2/accounts";
    private const int Warehouse = 1;
    private const int OtherWarehouse = 2;

    private readonly string directory = PerformanceLogTests.NewTempDirectory();
    private readonly List<IDisposable> disposables = [];

    public void Dispose()
    {
        foreach (var disposable in disposables)
            disposable.Dispose();
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    // The API against the test database, with its own access log folder.
    private WebApplicationFactory<Program> Factory()
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CargoHub"] = fixture.ConnectionString,
                    ["BlockadeDetection:Enabled"] = "false",
                    ["AccessLog:LogDirectory"] = directory,
                }));
        });
        disposables.Add(factory);
        return factory;
    }

    private HttpClient Client(WebApplicationFactory<Program> factory, string? apiKey)
    {
        var client = factory.CreateClient();
        if (apiKey is not null)
            client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, apiKey);
        disposables.Add(client);
        return client;
    }

    private HttpClient FixtureClient(string apiKey)
    {
        var client = fixture.CreateUnauthenticatedClient();
        client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, apiKey);
        disposables.Add(client);
        return client;
    }

    private static async Task<CreatedAccount> CreateAsync(HttpClient caller, string role, int? warehouseId = null)
    {
        var response = await caller.PostAsJsonAsync(AccountsUrl, new Dictionary<string, object?>
        {
            ["role"] = role,
            ["name"] = $"Audit {role}",
            ["email"] = $"audit-{Guid.NewGuid():N}@cargohub.nl",
            ["warehouseId"] = warehouseId,
            ["app"] = "integration-tests"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedAccount>())!;
    }

    // A root, admin, floormanager and user in a warehouse; each created by the role above it.
    private sealed record Team(CreatedAccount Root, CreatedAccount Admin, CreatedAccount Floormanager, CreatedAccount User);

    private async Task<Team> CreateTeamAsync(int warehouseId)
    {
        var root = await CreateAsync(fixture.Client, "root", warehouseId);
        var admin = await CreateAsync(FixtureClient(root.ApiKey), "admin");
        var adminClient = FixtureClient(admin.ApiKey);
        var floormanager = await CreateAsync(adminClient, "floormanager");
        var user = await CreateAsync(adminClient, "user");
        return new Team(root, admin, floormanager, user);
    }

    private static string Line(int? account, string? role, string endpoint, string timestamp) =>
        JsonSerializer.Serialize(new AccessEntry(endpoint, "GET", account, role, 200, timestamp));

    // Known lines in 2020, so the requests of the test itself (logged today) stay out of range.
    private void WriteLines(string container, string fileName, params string[] lines)
    {
        Directory.CreateDirectory(Path.Combine(directory, container));
        File.WriteAllLines(Path.Combine(directory, container, fileName), lines);
    }

    // NFR-3.4: every request gives exactly one line in the right format, 401 and 403 too.

    [Fact]
    public async Task EveryRequest_GivesExactlyOneLineInTheRightFormat_AlsoWhenRefused()
    {
        var team = await CreateTeamAsync(Warehouse);
        var superroot = (await fixture.Client.GetFromJsonAsync<Account>($"{AccountsUrl}/me"))!;

        await using (var factory = Factory())
        {
            async Task Send(string? apiKey, HttpMethod method, string url)
            {
                using var request = new HttpRequestMessage(method, url);
                if (method == HttpMethod.Post)
                    request.Content = JsonContent.Create(new { });
                (await Client(factory, apiKey).SendAsync(request)).Dispose();
            }

            await Send(fixture.ReadOnlyApiKey, HttpMethod.Get, "/api/v2/warehouses/1");   // 200
            await Send(null, HttpMethod.Get, "/api/v2/warehouses/1");                     // 401, no key
            await Send("not-a-valid-key", HttpMethod.Get, "/api/v2/warehouses/1");        // 401, unknown key
            await Send(team.User.ApiKey, HttpMethod.Get, Endpoint + "?from=2020-01-01&to=2020-01-01"); // 403, role
            await Send(fixture.ReadOnlyApiKey, HttpMethod.Post, "/api/v2/warehouses");     // 403, permission
            await Send(fixture.Client.DefaultRequestHeaders.GetValues(ApiKeyMiddleware.HeaderName).Single(),
                HttpMethod.Get, Endpoint + "?from=2020-01-01&to=2020-01-01");             // 200, superroot
        }
        // Stopping the API has written everything that was still queued.

        var file = Assert.Single(Directory.GetFiles(directory, "access-*.log", SearchOption.AllDirectories));
        Assert.Matches(@"^access-\d{2}-\d{2}-\d{4}\.log$", Path.GetFileName(file));
        var lines = await File.ReadAllLinesAsync(file);
        Assert.Equal(6, lines.Length);

        var readOnly = await fixture.QueryIntAsync(
            "SELECT `id` FROM `account` WHERE `email` = 'user.vgh-amb@cargohub.nl'");
        var expected = new (string Endpoint, string Method, int? Account, string? Role, int Status)[]
        {
            ("/api/v2/warehouses/1", "GET", readOnly, "user", 200),
            ("/api/v2/warehouses/1", "GET", null, null, 401),
            ("/api/v2/warehouses/1", "GET", null, null, 401),
            (Endpoint, "GET", team.User.Id, "user", 403),
            ("/api/v2/warehouses", "POST", readOnly, "user", 403),
            (Endpoint, "GET", superroot.Id, "superroot", 200),
        };

        for (var i = 0; i < lines.Length; i++)
        {
            using var json = JsonDocument.Parse(lines[i]);
            var root = json.RootElement;
            Assert.Equal(
                ["endpoint", "method", "account", "role", "status_code", "timestamp"],
                root.EnumerateObject().Select(p => p.Name));
            Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$", root.GetProperty("timestamp").GetString());

            var (endpoint, method, account, role, status) = expected[i];
            Assert.Equal(endpoint, root.GetProperty("endpoint").GetString());
            Assert.Equal(method, root.GetProperty("method").GetString());
            if (account is null)
                Assert.Equal(JsonValueKind.Null, root.GetProperty("account").ValueKind);
            else
                Assert.Equal(account, root.GetProperty("account").GetInt32());
            Assert.Equal(role, root.GetProperty("role").GetString());
            Assert.Equal(status, root.GetProperty("status_code").GetInt32());
        }
    }

    // NFR-3.3: who may read the audits, and what they see.

    [Theory]
    [InlineData("user")]
    [InlineData("floormanager")]
    public async Task Audits_ReturnForbidden_ForRolesBelowAdmin(string role)
    {
        var team = await CreateTeamAsync(Warehouse);
        var account = role == "user" ? team.User : team.Floormanager;
        using var client = Client(Factory(), account.ApiKey);

        using var response = await client.GetAsync(Endpoint + "?from=2020-01-01&to=2020-01-02");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Audits_WithoutApiKeyReturn401()
    {
        using var client = Client(Factory(), apiKey: null);

        using var response = await client.GetAsync(Endpoint + "?from=2020-01-01&to=2020-01-02");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_SeesOnlyTheLinesOfAccountsInItsOwnWarehouse()
    {
        var own = await CreateTeamAsync(Warehouse);
        var other = await CreateTeamAsync(OtherWarehouse);
        WriteLines("api-a", "access-01-01-2020.log",
            Line(own.User.Id, "user", "/api/v2/items/1", "2020-01-01T10:00:00"),
            Line(other.User.Id, "user", "/api/v2/items/2", "2020-01-01T11:00:00"),
            Line(null, null, "/api/v2/items/3", "2020-01-01T12:00:00"));
        WriteLines("api-b", "access-02-01-2020.log",
            Line(own.Admin.Id, "admin", "/api/v2/orders", "2020-01-02T09:00:00"),
            Line(other.Admin.Id, "admin", "/api/v2/orders/1", "2020-01-02T10:00:00"));
        using var client = Client(Factory(), own.Admin.ApiKey);

        var report = await client.GetFromJsonAsync<AccessAuditReport>(Endpoint + "?from=2020-01-01&to=2020-01-02");

        Assert.NotNull(report);
        Assert.Equal(2, report.TotalRequests);
        Assert.Equal([own.User.Id, own.Admin.Id], report.Requests.Select(r => r.Account));
        Assert.DoesNotContain(report.Requests, r => r.Account == other.User.Id || r.Account == other.Admin.Id);
    }

    [Fact]
    public async Task Root_SeesEveryLine_AndTheResponseIsNotCached()
    {
        var own = await CreateTeamAsync(Warehouse);
        var other = await CreateTeamAsync(OtherWarehouse);
        WriteLines("api-a", "access-01-01-2020.log",
            Line(own.User.Id, "user", "/api/v2/items/1", "2020-01-01T10:00:00"),
            Line(other.User.Id, "user", "/api/v2/items/2", "2020-01-01T11:00:00"),
            Line(null, null, "/api/v2/items/3", "2020-01-01T12:00:00"));
        WriteLines("api-a", "access-03-01-2020.log",
            Line(own.User.Id, "user", "/outside-the-range", "2020-01-03T00:00:00"));
        using var client = Client(Factory(), own.Root.ApiKey);

        using var response = await client.GetAsync(Endpoint + "?from=2020-01-01&to=2020-01-02");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var report = await response.Content.ReadFromJsonAsync<AccessAuditReport>();
        Assert.NotNull(report);
        Assert.Equal(new DateOnly(2020, 1, 1), report.From);
        Assert.Equal(new DateOnly(2020, 1, 2), report.To);
        Assert.Equal(["/api/v2/items/1", "/api/v2/items/2", "/api/v2/items/3"], report.Requests.Select(r => r.Endpoint));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?from=2020-01-01")]
    [InlineData("?to=2020-01-01")]
    [InlineData("?from=2020-13-01&to=2020-12-31")]
    [InlineData("?from=01-01-2020&to=02-01-2020")]
    [InlineData("?from=abc&to=2020-01-01")]
    [InlineData("?from=2020-01-01T10:00:00&to=2020-01-02")]
    [InlineData("?from=2020-01-02&to=2020-01-01")]
    public async Task Audits_InvalidOrReversedDatesReturn400(string query)
    {
        var team = await CreateTeamAsync(Warehouse);
        using var client = Client(Factory(), team.Admin.ApiKey);

        using var response = await client.GetAsync(Endpoint + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
