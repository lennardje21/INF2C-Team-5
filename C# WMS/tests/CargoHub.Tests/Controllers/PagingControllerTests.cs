using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CargoHub.Api.Models;
using CargoHub.Tests.Fixtures;

namespace CargoHub.Tests.Controllers;

// FR-1: page, size, from, to and sort on the list endpoints.
[Collection("Api")]
public sealed class PagingControllerTests(ApiFixture fixture)
{
    private const string Base = "/api/v2";
    private readonly HttpClient _client = fixture.Client;

    // Three list endpoints with plenty of seeded rows; the second value is the table behind it.
    public static TheoryData<string, string> Endpoints => new()
    {
        { "items", "item" },
        { "orders", "order" },
        { "shipments", "shipment" }
    };

    public static TheoryData<string> AllListEndpoints => new()
    {
        "accounts", "clients", "inventories", "item_groups", "item_lines", "item_types", "items",
        "locations", "orders", "shipments", "suppliers", "transfers", "warehouses"
    };

    private async Task<JsonElement> GetOkAsync(string url)
    {
        using var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static List<int> Ids(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetInt32()).ToList();

    private Task<int> CountAsync(string table) => fixture.QueryIntAsync($"SELECT COUNT(*) FROM `{table}`");

    // Defaults: page 1, size 50, newest first

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task NoParameters_ReturnsTheFirstPageOf50NewestFirst(string resource, string table)
    {
        var total = await CountAsync(table);

        var page = await GetOkAsync($"{Base}/{resource}");

        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(50, page.GetProperty("size").GetInt32());
        Assert.Equal(total, page.GetProperty("total").GetInt32());
        Assert.Equal((int)Math.Ceiling(total / 50.0), page.GetProperty("totalPages").GetInt32());
        Assert.Equal(
            await fixture.QueryIntListAsync(
                $"SELECT `id` FROM `{table}` ORDER BY `updated_at` DESC, `id` DESC LIMIT 50"),
            Ids(page));
    }

    [Fact]
    public async Task Response_HasExactlyTheDocumentedFields()
    {
        var page = await GetOkAsync($"{Base}/items?size=1");

        Assert.Equal(
            ["items", "page", "size", "total", "totalPages"],
            page.EnumerateObject().Select(property => property.Name).Order().ToArray());
    }

    [Theory]
    [MemberData(nameof(AllListEndpoints))]
    public async Task EveryListEndpoint_ReturnsThePagedFormat(string resource)
    {
        var page = await GetOkAsync($"{Base}/{resource}?size=2");

        var rows = page.GetProperty("items").GetArrayLength();
        var total = page.GetProperty("total").GetInt32();
        Assert.InRange(rows, 1, 2);
        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(2, page.GetProperty("size").GetInt32());
        Assert.True(total >= rows);
        Assert.Equal((int)Math.Ceiling(total / 2.0), page.GetProperty("totalPages").GetInt32());
    }

    // Combinations

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task FromToSortPageAndSize_CanBeCombined(string resource, string table)
    {
        // A window around the middle of the data, so that there are well over two pages of 10.
        var count = await CountAsync(table);
        var from = await fixture.QueryStringAsync(
            $"SELECT DATE_FORMAT(`updated_at`, '%Y-%m-%d') FROM `{table}` ORDER BY `updated_at` LIMIT 1 OFFSET @offset",
            ("@offset", count / 4));
        var to = await fixture.QueryStringAsync(
            $"SELECT DATE_FORMAT(`updated_at`, '%Y-%m-%d') FROM `{table}` ORDER BY `updated_at` LIMIT 1 OFFSET @offset",
            ("@offset", count * 3 / 4));
        const string window = "`updated_at` >= @from AND `updated_at` < DATE_ADD(@to, INTERVAL 1 DAY)";
        var parameters = new[] { ("@from", (object)from), ("@to", to) };
        var expectedTotal = await fixture.QueryIntAsync($"SELECT COUNT(*) FROM `{table}` WHERE {window}", parameters);
        Assert.True(expectedTotal > 20);

        var page = await GetOkAsync($"{Base}/{resource}?from={from}&to={to}&sort=asc&page=2&size=10");

        Assert.Equal(2, page.GetProperty("page").GetInt32());
        Assert.Equal(10, page.GetProperty("size").GetInt32());
        Assert.Equal(expectedTotal, page.GetProperty("total").GetInt32());
        Assert.Equal((int)Math.Ceiling(expectedTotal / 10.0), page.GetProperty("totalPages").GetInt32());
        Assert.Equal(
            await fixture.QueryIntListAsync(
                $"SELECT `id` FROM `{table}` WHERE {window} ORDER BY `updated_at` ASC, `id` ASC LIMIT 10 OFFSET 10",
                parameters),
            Ids(page));
    }

    [Theory]
    [InlineData("asc")]
    [InlineData("desc")]
    [InlineData("ASC")]
    public async Task Sort_OrdersByUpdatedAt(string sort)
    {
        var page = await GetOkAsync($"{Base}/items?sort={sort}&size=100");

        var updated = page.GetProperty("items").EnumerateArray()
            .Select(row => row.GetProperty("updatedAt").GetDateTime()).ToList();
        Assert.Equal(sort.Equals("asc", StringComparison.OrdinalIgnoreCase)
            ? updated.Order() : updated.OrderDescending(), updated);
    }

    [Fact]
    public async Task To_CountsTheWholeDay_AndFromStartsAtMidnight()
    {
        using var createResponse = await _client.PostAsJsonAsync($"{Base}/item_groups",
            new { name = $"Paging test {Guid.NewGuid():N}", description = "Paging test" });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = (await createResponse.Content.ReadFromJsonAsync<ItemGroup>())!;
        var day = DateOnly.FromDateTime(created.UpdatedAt);
        string Day(int offset) => day.AddDays(offset).ToString("yyyy-MM-dd");

        Assert.Contains(created.Id, Ids(await GetOkAsync($"{Base}/item_groups?from={Day(0)}&to={Day(0)}&size=100")));
        Assert.DoesNotContain(created.Id, Ids(await GetOkAsync($"{Base}/item_groups?to={Day(-1)}&size=100")));
        Assert.DoesNotContain(created.Id, Ids(await GetOkAsync($"{Base}/item_groups?from={Day(1)}&size=100")));
    }

    // Edges of the paging

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task LastPage_HoldsTheRemainingRows(string resource, string table)
    {
        var total = await CountAsync(table);
        var pages = (int)Math.Ceiling(total / 7.0);

        var page = await GetOkAsync($"{Base}/{resource}?size=7&page={pages}");

        Assert.Equal(pages, page.GetProperty("totalPages").GetInt32());
        Assert.Equal(total - (pages - 1) * 7, page.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task PageBeyondTheEnd_ReturnsAnEmptyListWithStatus200(string resource, string table)
    {
        var total = await CountAsync(table);
        var pages = (int)Math.Ceiling(total / 50.0);

        var page = await GetOkAsync($"{Base}/{resource}?page={pages + 1}");

        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(pages + 1, page.GetProperty("page").GetInt32());
        Assert.Equal(total, page.GetProperty("total").GetInt32());
        Assert.Equal(pages, page.GetProperty("totalPages").GetInt32());
    }

    [Fact]
    public async Task HugePageNumber_ReturnsAnEmptyListInsteadOfOverflowing()
    {
        var page = await GetOkAsync($"{Base}/items?page={int.MaxValue}&size=100");

        Assert.Empty(page.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task FilterWithoutMatches_ReturnsAnEmptyListWithTotalZero()
    {
        var page = await GetOkAsync($"{Base}/items?from=2999-01-01");

        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(0, page.GetProperty("total").GetInt32());
        Assert.Equal(0, page.GetProperty("totalPages").GetInt32());
    }

    [Fact]
    public async Task Size100_IsAllowed()
    {
        var page = await GetOkAsync($"{Base}/items?size=100");

        Assert.Equal(100, page.GetProperty("size").GetInt32());
        Assert.Equal(100, page.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("from=&to=&sort=&page=&size=")]
    [InlineData("from=2026-01-31&to=2026-01-31")]
    [InlineData("from=0001-01-01&to=9999-12-31")]
    [InlineData("from=2026-11-23T14:30:00")]
    [InlineData("from=2026-11-23T14:30:00&to=2026-11-23T14:30:00")]
    [InlineData("from=2026-11-23T14:30:00Z&to=2026-11-24T09:00:00.5Z")]
    [InlineData("from=2026-11-23T14:30:00%2B01:00&to=2026-11-23")]
    [InlineData("from=2026-11-23T14:30&sort=asc&page=2&size=10")]
    public async Task EmptyExtremeAndDateTimeValues_AreAccepted(string query)
    {
        await GetOkAsync($"{Base}/items?{query}");
    }

    [Fact]
    public async Task ADateTime_FiltersOnThatMoment_ADateOnTheWholeDay()
    {
        using var createResponse = await _client.PostAsJsonAsync($"{Base}/item_groups",
            new { name = $"Paging time test {Guid.NewGuid():N}", description = "Paging test" });
        var created = (await createResponse.Content.ReadFromJsonAsync<ItemGroup>())!;
        string At(TimeSpan shift) => created.UpdatedAt.Add(shift).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'");
        var microsecond = TimeSpan.FromTicks(TimeSpan.TicksPerMicrosecond);
        async Task<bool> Contains(string query) =>
            Ids(await GetOkAsync($"{Base}/item_groups?{query}&size=100")).Contains(created.Id);

        // Exactly at its own moment, from and to both include it ...
        Assert.True(await Contains($"from={At(TimeSpan.Zero)}&to={At(TimeSpan.Zero)}"));
        // ... a microsecond before or after leaves it out.
        Assert.False(await Contains($"from={At(microsecond)}"));
        Assert.False(await Contains($"to={At(-microsecond)}"));
        Assert.True(await Contains($"from={At(-microsecond)}"));
        Assert.True(await Contains($"to={At(microsecond)}"));
        // Without a time zone the value is UTC.
        Assert.True(await Contains($"from={At(-TimeSpan.FromSeconds(1)).TrimEnd('Z')}"));
        Assert.False(await Contains($"from={At(TimeSpan.FromSeconds(1)).TrimEnd('Z')}"));
        // An offset is converted: the same moment, an hour later on the clock in UTC+1.
        var local = created.UpdatedAt.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF") + "%2B01:00";
        Assert.True(await Contains($"from={local}&to={local}"));
        // A date with no time keeps meaning the whole day.
        var day = created.UpdatedAt.ToString("yyyy-MM-dd");
        Assert.True(await Contains($"from={day}&to={day}"));
    }

    [Fact]
    public async Task EachPage_ContinuesWhereThePreviousEnded()
    {
        var all = new List<int>();
        for (var number = 1; number <= 3; number++)
            all.AddRange(Ids(await GetOkAsync($"{Base}/item_lines?size=5&page={number}")));

        var expected = await fixture.QueryIntListAsync(
            "SELECT `id` FROM `item_line` ORDER BY `updated_at` DESC, `id` DESC LIMIT 15");
        Assert.Equal(expected, all);
    }

    [Fact]
    public async Task Accounts_PageThroughWhatTheCallerMaySee()
    {
        var first = await _client.GetPageAsync<Account>($"{Base}/accounts?size=1&sort=asc");
        var all = await _client.GetAllAsync<Account>($"{Base}/accounts");

        Assert.Single(first.Items);
        Assert.Equal(first.Total, all.Count);
        Assert.Equal(all[0].Id, first.Items[0].Id);
        Assert.Equal(all.Count, all.Select(account => account.Id).Distinct().Count());
    }

    // Lists inside one record (FR-1.2: every GET endpoint that returns a list)

    public static TheoryData<string> NestedEndpoints => new()
    {
        "clients/{client}/orders", "item_groups/{group}/items", "item_lines/{line}/items",
        "item_types/{type}/items", "items/{inventoryItem}/inventory", "orders/{order}/items",
        "shipments/{shipment}/items", "shipments/{shipment}/orders", "suppliers/{supplier}/items",
        "transfers/{transfer}/items", "warehouses/{warehouse}/locations"
    };

    // Fills in the id of a parent that has rows to list.
    private async Task<string> ResolveAsync(string path)
    {
        async Task<string> Id(string sql) => (await fixture.QueryIntAsync(sql)).ToString();
        return $"{Base}/" + path
            .Replace("{client}", await Id("SELECT `client_id` FROM `order` LIMIT 1"))
            .Replace("{group}", await Id("SELECT `item_group_id` FROM `item` LIMIT 1"))
            .Replace("{line}", await Id("SELECT `item_line_id` FROM `item` LIMIT 1"))
            .Replace("{type}", await Id("SELECT `item_type_id` FROM `item` LIMIT 1"))
            .Replace("{inventoryItem}", await Id("SELECT `item_id` FROM `inventory` LIMIT 1"))
            .Replace("{order}", await Id("SELECT `order_id` FROM `order_item` LIMIT 1"))
            .Replace("{shipment}", await Id("SELECT `shipment_id` FROM `shipment_item` LIMIT 1"))
            .Replace("{supplier}", await Id("SELECT `supplier_id` FROM `item` LIMIT 1"))
            .Replace("{transfer}", await Id("SELECT `transfer_id` FROM `transfer_item` LIMIT 1"))
            .Replace("{warehouse}", await Id("SELECT `warehouse_id` FROM `location` LIMIT 1"));
    }

    [Theory]
    [MemberData(nameof(NestedEndpoints))]
    public async Task NestedList_ReturnsThePagedFormat(string path)
    {
        var page = await GetOkAsync(await ResolveAsync(path) + "?size=1");

        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(1, page.GetProperty("size").GetInt32());
        var total = page.GetProperty("total").GetInt32();
        Assert.True(total >= 1);
        Assert.Equal(total, page.GetProperty("totalPages").GetInt32());
    }

    [Theory]
    [MemberData(nameof(NestedEndpoints))]
    public async Task NestedList_RejectsInvalidParameters(string path)
    {
        var url = await ResolveAsync(path);
        foreach (var (query, parameter) in new[]
                 { ("size=101", "size"), ("page=0", "page"), ("sort=up", "sort"), ("from=x", "from"),
                   ("from=2026-02-01&to=2026-01-01", "from") })
        {
            using var response = await _client.GetAsync($"{url}?{query}");
            using var _ = await AssertBadRequestAsync(response, parameter);
        }
    }

    [Theory]
    [MemberData(nameof(NestedEndpoints))]
    public async Task NestedList_PageBeyondTheEnd_ReturnsAnEmptyListWithStatus200(string path)
    {
        var page = await GetOkAsync(await ResolveAsync(path) + "?page=999999");

        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.True(page.GetProperty("total").GetInt32() >= 1);
    }

    [Fact]
    public async Task WarehouseLocations_ArePagedFilteredAndSortedOnTheirUpdatedAt()
    {
        var total = await fixture.QueryIntAsync("SELECT COUNT(*) FROM `location` WHERE `warehouse_id` = 1");
        Assert.True(total > 10);

        // size=1 used to give all of them
        var one = await GetOkAsync($"{Base}/warehouses/1/locations?size=1");
        var asc = await GetOkAsync($"{Base}/warehouses/1/locations?size=10&page=2&sort=asc");
        var none = await GetOkAsync($"{Base}/warehouses/1/locations?from=2999-01-01");

        Assert.Equal(1, one.GetProperty("items").GetArrayLength());
        Assert.Equal(total, one.GetProperty("total").GetInt32());
        Assert.Equal(
            await fixture.QueryIntListAsync(
                "SELECT `id` FROM `location` WHERE `warehouse_id` = 1 ORDER BY `updated_at`, `id` LIMIT 10 OFFSET 10"),
            Ids(asc));
        Assert.Equal(0, none.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ClientOrders_ArePagedAcrossAllThreeClientFields()
    {
        const string client = "(`client_id` = 1 OR `ship_to_client_id` = 1 OR `bill_to_client_id` = 1)";
        var total = await fixture.QueryIntAsync($"SELECT COUNT(*) FROM `order` WHERE {client}");
        Assert.True(total > 5);

        var page = await GetOkAsync($"{Base}/clients/1/orders?size=5&page=2");

        Assert.Equal(total, page.GetProperty("total").GetInt32());
        Assert.Equal(
            await fixture.QueryIntListAsync(
                $"SELECT `id` FROM `order` WHERE {client} ORDER BY `updated_at` DESC, `id` DESC LIMIT 5 OFFSET 5"),
            Ids(page));
        // Each order still comes with its items.
        foreach (var order in page.GetProperty("items").EnumerateArray())
        {
            var expectedItems = await fixture.QueryIntAsync(
                "SELECT COUNT(*) FROM `order_item` WHERE `order_id` = @id", ("@id", order.GetProperty("id").GetInt32()));
            Assert.Equal(expectedItems, order.GetProperty("items").GetArrayLength());
        }
    }

    [Fact]
    public async Task ItemInventory_IsPagedOnTheInventoryRows()
    {
        var itemId = await fixture.QueryIntAsync("SELECT `item_id` FROM `inventory` LIMIT 1");
        var total = await fixture.QueryIntAsync("SELECT COUNT(*) FROM `inventory` WHERE `item_id` = @id", ("@id", itemId));
        Assert.True(total > 1);

        var page = await _client.GetPageAsync<Inventory>($"{Base}/items/{itemId}/inventory?size=1&page=2&sort=asc");

        Assert.Equal(total, page.Total);
        var expected = await fixture.QueryIntAsync(
            "SELECT `location_id` FROM `inventory` WHERE `item_id` = @id ORDER BY `updated_at`, `location_id` LIMIT 1 OFFSET 1",
            ("@id", itemId));
        Assert.Equal(expected, Assert.Single(page.Items).LocationId);
    }

    [Theory]
    [InlineData("item_groups", "item_group_id")]
    [InlineData("item_lines", "item_line_id")]
    [InlineData("item_types", "item_type_id")]
    public async Task ItemIdLists_AreOrderedOnTheUpdatedAtOfTheItems(string resource, string column)
    {
        var parent = await fixture.QueryIntAsync($"SELECT `{column}` FROM `item` GROUP BY `{column}` HAVING COUNT(*) > 5 LIMIT 1");

        var page = await GetOkAsync($"{Base}/{resource}/{parent}/items?size=5");

        Assert.Equal(
            await fixture.QueryIntListAsync(
                $"SELECT `id` FROM `item` WHERE `{column}` = @id ORDER BY `updated_at` DESC, `id` DESC LIMIT 5",
                ("@id", parent)),
            page.GetProperty("items").EnumerateArray().Select(id => id.GetInt32()).ToList());
    }

    [Fact]
    public async Task OrderLines_UseTheUpdatedAtOfTheirOrder()
    {
        var orderId = await fixture.QueryIntAsync(
            "SELECT `order_id` FROM `order_item` GROUP BY `order_id` HAVING COUNT(*) > 2 LIMIT 1");
        var lineIds = await fixture.QueryIntListAsync(
            "SELECT `id` FROM `order_item` WHERE `order_id` = @id ORDER BY `id`", ("@id", orderId));
        var order = (await _client.GetFromJsonAsync<Order>($"{Base}/orders/{orderId}"))!;
        var day = DateOnly.FromDateTime(order.UpdatedAt);
        string Day(int offset) => day.AddDays(offset).ToString("yyyy-MM-dd");
        var url = $"{Base}/orders/{orderId}/items";

        // Without parameters: the newest first, and the lines share the order's timestamp, so highest id first.
        Assert.Equal(Enumerable.Reverse(lineIds), Ids(await GetOkAsync(url)));
        Assert.Equal(lineIds, Ids(await GetOkAsync($"{url}?sort=asc")));
        Assert.Equal(lineIds.Count, (await GetOkAsync(url)).GetProperty("total").GetInt32());
        Assert.Equal([lineIds[1]], Ids(await GetOkAsync($"{url}?sort=asc&size=1&page=2")));

        // The whole order is in or out of the range.
        Assert.Equal(lineIds.Count, (await GetOkAsync($"{url}?from={Day(0)}&to={Day(0)}")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await GetOkAsync($"{url}?from={Day(1)}")).GetProperty("total").GetInt32());
        Assert.Equal(0, (await GetOkAsync($"{url}?to={Day(-1)}")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ShipmentOrders_IsOneOrderInThePagedFormat()
    {
        var page = await _client.GetPageAsync<int>($"{Base}/shipments/1/orders");

        Assert.Equal([1], page.Items);
        Assert.Equal((1, 1, 1), (page.Page, page.Total, page.TotalPages));
        Assert.Empty((await _client.GetPageAsync<int>($"{Base}/shipments/1/orders?from=2999-01-01")).Items);
        Assert.Empty((await _client.GetPageAsync<int>($"{Base}/shipments/1/orders?page=2")).Items);
    }

    [Fact]
    public async Task UnknownParent_StillGivesNotFound_ExceptForTheIdLists()
    {
        foreach (var path in new[] { "clients/999999/orders", "orders/999999/items", "shipments/999999/items",
                     "shipments/999999/orders", "transfers/999999/items", "warehouses/999999/locations",
                     "items/999999/inventory" })
        {
            using var response = await _client.GetAsync($"{Base}/{path}?size=5");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    // Validation (FR-1.4): 400, and the message names the parameter

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("page=-1", "page")]
    [InlineData("page=abc", "page")]
    [InlineData("page=99999999999", "page")]
    [InlineData("page=1.5", "page")]
    [InlineData("size=0", "size")]
    [InlineData("size=-1", "size")]
    [InlineData("size=101", "size")]
    [InlineData("size=abc", "size")]
    [InlineData("from=yesterday", "from")]
    [InlineData("from=01-01-2026", "from")]
    [InlineData("from=2026-1-1", "from")]
    [InlineData("from=2026-02-30", "from")]
    [InlineData("from=2026-13-01", "from")]
    [InlineData("from=2026-11-23T25:00:00", "from")]
    [InlineData("from=2026-11-23%2014:30:00", "from")]
    [InlineData("to=2026-11-23T14:30:00%2B99:00", "to")]
    [InlineData("from=2026-11-23T14:30:00&to=2026-11-23T14:29:59", "from")]
    [InlineData("to=abc", "to")]
    [InlineData("to=31/01/2026", "to")]
    [InlineData("from=2026-02-01&to=2026-01-31", "from")]
    [InlineData("sort=up", "sort")]
    [InlineData("sort=ascending", "sort")]
    [InlineData("sort=updated_at", "sort")]
    public async Task InvalidParameter_ReturnsBadRequestNamingTheParameter(string query, string parameter)
    {
        using var response = await _client.GetAsync($"{Base}/items?{query}");

        using var _ = await AssertBadRequestAsync(response, parameter);
    }

    [Theory]
    [MemberData(nameof(AllListEndpoints))]
    public async Task EveryListEndpoint_RejectsInvalidParameters(string resource)
    {
        foreach (var (query, parameter) in new[] { ("size=101", "size"), ("sort=up", "sort"), ("from=x", "from") })
        {
            using var response = await _client.GetAsync($"{Base}/{resource}?{query}");
            using var _ = await AssertBadRequestAsync(response, parameter);
        }
    }

    [Fact]
    public async Task SeveralInvalidParameters_AreAllReported()
    {
        using var response = await _client.GetAsync($"{Base}/items?page=0&size=0&sort=up");

        using var document = await AssertBadRequestAsync(response, "page");
        var errors = document.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("size", out _));
        Assert.True(errors.TryGetProperty("sort", out _));
    }

    private static async Task<JsonDocument> AssertBadRequestAsync(HttpResponseMessage response, string parameter)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, document.RootElement.GetProperty("status").GetInt32());
        var errors = document.RootElement.GetProperty("errors").EnumerateObject().ToList();
        var error = Assert.Single(errors, e => e.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(error.Value.EnumerateArray());
        return document;
    }

    // Documentation (FR-1.3): /api/v2/docs is generated from /openapi/v2.json

    [Fact]
    public async Task OpenApi_DescribesTheParametersAndThePagedResponse()
    {
        using var client = fixture.CreateUnauthenticatedClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v2.json"));
        var root = document.RootElement;

        var get = root.GetProperty("paths").GetProperty("/api/v2/items").GetProperty("get");
        Assert.Equal(
            ["from", "page", "size", "sort", "to"],
            get.GetProperty("parameters").EnumerateArray()
                .Select(parameter => parameter.GetProperty("name").GetString()!).Order().ToArray());
        var response = get.GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.EndsWith("/PagedResultOfItem", response);
        Assert.True(get.GetProperty("responses").TryGetProperty("400", out _));

        var schema = root.GetProperty("components").GetProperty("schemas").GetProperty("PagedResultOfItem");
        Assert.Equal(
            ["items", "page", "size", "total", "totalPages"],
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray());
    }
}
