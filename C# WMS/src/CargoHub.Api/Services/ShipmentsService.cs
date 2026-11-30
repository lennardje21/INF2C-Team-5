using CargoHub.Api.Data;
using CargoHub.Api.Models;
using MySqlConnector;

namespace CargoHub.Api.Services;

/// <summary>Business logic for shipments; each change runs in one transaction.</summary>
public sealed class ShipmentsService(
    MySqlConnectionFactory factory,
    MySqlRepository<Shipment> shipments,
    MySqlRepository<ShipmentItem> shipmentItems)
{
    private static readonly string[] ShipmentTypes = ["Incoming", "Outgoing"];
    private static readonly string[] ShipmentStatuses = ["Scheduled", "Transit", "Delivered"];
    private static readonly string[] ShippingMethods = ["Standard", "Express", "Overnight", "Freight"];
    private static readonly string[] PaymentTypes = ["Manual", "Automated"];
    private static readonly DateTime MinShipmentDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MaxShipmentDate = new(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const int MaxTextLength = 255;
    private const int MaxItems = 100;
    private const int MaxAmount = 1_000_000;

    /// <summary>Returns one page of shipments with their items.</summary>
    public async Task<PagedResult<Shipment>> GetPageAsync(
        PageRequest page, CancellationToken cancellationToken = default)
    {
        var result = await shipments.GetAsync(page, cancellationToken: cancellationToken);
        var itemsByShipment = (await shipmentItems.GetAsync(
                new Dictionary<string, object?> { ["shipment_id"] = result.Items.Select(s => s.Id) },
                cancellationToken))
            .ToLookup(i => i.ShipmentId);
        foreach (var shipment in result.Items)
            shipment.Items = itemsByShipment[shipment.Id].ToList();
        return result;
    }

    /// <summary>Returns one shipment with its items, or null if not found.</summary>
    public async Task<Shipment?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = await factory.OpenAsync(cancellationToken);
        return await FindAsync(connection, null, id, cancellationToken);
    }

    /// <summary>
    /// Returns one page of the items of a shipment, or null if not found. A shipment line has no
    /// updated_at of its own: from, to and sort use the one of its shipment (see OrdersService.GetItemsAsync).
    /// </summary>
    public async Task<PagedResult<ShipmentItem>?> GetItemsAsync(
        int id, PageRequest page, CancellationToken cancellationToken = default)
    {
        var shipment = await GetByIdAsync(id, cancellationToken);
        return shipment is null ? null : page.Apply(shipment.Items, _ => shipment.UpdatedAt, item => item.Id);
    }

    /// <summary>
    /// Returns one page of the ids of the orders of a shipment, or null if not found. That is the one
    /// order the shipment points to, dated by the shipment.
    /// </summary>
    public async Task<PagedResult<int>?> GetOrdersAsync(
        int id, PageRequest page, CancellationToken cancellationToken = default)
    {
        var shipment = await GetByIdAsync(id, cancellationToken);
        return shipment is null ? null : page.Apply(new[] { shipment.OrderId }, _ => shipment.UpdatedAt, orderId => orderId);
    }

    /// <summary>
    /// Creates a shipment with its items; id, reference and timestamps are set here.
    /// Does not change the inventory, same as the Python API.
    /// </summary>
    public async Task<Shipment> CreateAsync(Shipment shipment, CancellationToken cancellationToken = default)
    {
        ValidateShipment(shipment);
        ValidateItems(shipment.Items);
        var now = DateTime.UtcNow;
        shipment.Id = 0;
        shipment.ShipmentDate = AsUtc(shipment.ShipmentDate);
        shipment.CreatedAt = now;
        shipment.UpdatedAt = now;

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // The reference uses the id, which MySQL only assigns on insert.
            shipment.Reference = string.Empty;
            await shipments.InsertAsync(shipment, connection, transaction, cancellationToken);
            shipment.Reference = ReferenceFor(shipment.Id);
            await shipments.UpdateAsync(shipment, connection, transaction, cancellationToken);
            await InsertItemsAsync(shipment.Id, shipment.Items, connection, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.NoReferencedRow2)
        {
            throw new ArgumentException("The order or one of the items does not exist.", e);
        }
        return shipment;
    }

    /// <summary>Updates the shipment's fields, not its items. Returns false if not found.</summary>
    public async Task<bool> UpdateAsync(int id, Shipment shipment, CancellationToken cancellationToken = default)
    {
        ValidateShipment(shipment);

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var existing = await LockAsync(connection, transaction, id, cancellationToken);
        if (existing is null)
            return false;

        shipment.Id = id;
        shipment.Reference = existing.Reference;
        shipment.ShipmentDate = AsUtc(shipment.ShipmentDate);
        shipment.CreatedAt = existing.CreatedAt;
        shipment.UpdatedAt = DateTime.UtcNow;
        try
        {
            await shipments.UpdateAsync(shipment, connection, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.NoReferencedRow2)
        {
            throw new ArgumentException($"Order {shipment.OrderId} does not exist.", e);
        }
        return true;
    }

    /// <summary>Links the shipment to another order. Returns false if not found.</summary>
    public async Task<bool> UpdateOrdersAsync(int id, IReadOnlyList<int> orderIds,
        CancellationToken cancellationToken = default)
    {
        if (orderIds.Count != 1)
            throw new ArgumentException("A shipment must belong to exactly one order.");

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var shipment = await LockAsync(connection, transaction, id, cancellationToken);
        if (shipment is null)
            return false;

        shipment.OrderId = orderIds[0];
        shipment.UpdatedAt = DateTime.UtcNow;
        try
        {
            await shipments.UpdateAsync(shipment, connection, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.NoReferencedRow2)
        {
            throw new ArgumentException($"Order {orderIds[0]} does not exist.", e);
        }
        return true;
    }

    /// <summary>Replaces the items and updates quantity_ordered in the inventory. Returns false if not found.</summary>
    public async Task<bool> UpdateItemsAsync(int id, IReadOnlyList<ShipmentItem> items,
        CancellationToken cancellationToken = default)
    {
        ValidateItems(items);

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var shipment = await LockAsync(connection, transaction, id, cancellationToken);
        if (shipment is null)
            return false;

        var oldAmounts = shipment.Items.ToDictionary(i => i.ItemId, i => i.Amount);
        var newAmounts = items.ToDictionary(i => i.ItemId, i => i.Amount);
        var now = DateTime.UtcNow;
        try
        {
            foreach (var itemId in oldAmounts.Keys.Union(newAmounts.Keys))
            {
                var delta = newAmounts.GetValueOrDefault(itemId) - oldAmounts.GetValueOrDefault(itemId);
                if (delta != 0)
                    await AddToQuantityOrderedAsync(itemId, delta, now, connection, transaction, cancellationToken);
            }

            foreach (var old in shipment.Items)
                await shipmentItems.DeleteAsync(old, connection, transaction, cancellationToken);
            await InsertItemsAsync(id, items, connection, transaction, cancellationToken);

            shipment.UpdatedAt = now;
            await shipments.UpdateAsync(shipment, connection, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.NoReferencedRow2)
        {
            throw new ArgumentException("One of the items does not exist.", e);
        }
        return true;
    }

    /// <summary>
    /// Deletes the shipment and its items. Returns false if not found.
    /// Does not change the inventory, same as the Python API.
    /// </summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var shipment = await LockAsync(connection, transaction, id, cancellationToken);
        if (shipment is null)
            return false;

        // Items first: the database refuses to delete a shipment that still has items.
        foreach (var item in shipment.Items)
            await shipmentItems.DeleteAsync(item, connection, transaction, cancellationToken);
        await shipments.DeleteAsync(shipment, connection, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Loads one shipment with its items.</summary>
    private async Task<Shipment?> FindAsync(MySqlConnection connection, MySqlTransaction? transaction,
        int id, CancellationToken cancellationToken)
    {
        var shipment = (await shipments.GetAsync(connection, transaction,
            new Dictionary<string, object?> { ["id"] = id }, cancellationToken)).SingleOrDefault();
        if (shipment is not null)
            shipment.Items = (await shipmentItems.GetAsync(connection, transaction,
                new Dictionary<string, object?> { ["shipment_id"] = id }, cancellationToken)).ToList();
        return shipment;
    }

    /// <summary>Locks the shipment until the transaction ends, so changes to it run one at a time.</summary>
    private async Task<Shipment?> LockAsync(MySqlConnection connection, MySqlTransaction transaction,
        int id, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT `id` FROM `shipment` WHERE `id` = @id FOR UPDATE";
        command.Parameters.AddWithValue("@id", id);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            return null;
        return await FindAsync(connection, transaction, id, cancellationToken);
    }

    /// <summary>Inserts the items for a shipment.</summary>
    private async Task InsertItemsAsync(int shipmentId, IEnumerable<ShipmentItem> items,
        MySqlConnection connection, MySqlTransaction transaction, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            item.Id = 0;
            item.ShipmentId = shipmentId;
            await shipmentItems.InsertAsync(item, connection, transaction, cancellationToken);
        }
    }

    /// <summary>
    /// Adds the change in amount to quantity_ordered on the inventory row with the most stock.
    /// One UPDATE statement, so simultaneous requests cannot overwrite each other's change.
    /// </summary>
    private static async Task AddToQuantityOrderedAsync(int itemId, int delta, DateTime now,
        MySqlConnection connection, MySqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "UPDATE `inventory` SET `quantity_ordered` = GREATEST(0, `quantity_ordered` + @delta), " +
            "`updated_at` = @now WHERE `item_id` = @itemId " +
            "ORDER BY `quantity_on_hand` DESC, `location_id` LIMIT 1";
        command.Parameters.AddWithValue("@delta", delta);
        command.Parameters.AddWithValue("@now", now);
        command.Parameters.AddWithValue("@itemId", itemId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Builds the reference, e.g. SHP-006133.</summary>
    private static string ReferenceFor(int id) => $"SHP-{id:D6}";

    /// <summary>
    /// Trims the text fields, then checks that the required fields are filled in, fit in the
    /// database and use a known value, and that the order id and shipment date are valid.
    /// </summary>
    private static void ValidateShipment(Shipment shipment)
    {
        shipment.ShipmentType = shipment.ShipmentType?.Trim() ?? string.Empty;
        shipment.ShipmentStatus = shipment.ShipmentStatus?.Trim() ?? string.Empty;
        shipment.CarrierName = shipment.CarrierName?.Trim() ?? string.Empty;
        shipment.ShippingMethod = shipment.ShippingMethod?.Trim() ?? string.Empty;
        shipment.PaymentType = shipment.PaymentType?.Trim() ?? string.Empty;

        var fields = new (string Name, string Value)[]
        {
            (nameof(Shipment.ShipmentType), shipment.ShipmentType),
            (nameof(Shipment.ShipmentStatus), shipment.ShipmentStatus),
            (nameof(Shipment.CarrierName), shipment.CarrierName),
            (nameof(Shipment.ShippingMethod), shipment.ShippingMethod),
            (nameof(Shipment.PaymentType), shipment.PaymentType)
        };
        var missing = fields.Where(f => string.IsNullOrWhiteSpace(f.Value)).Select(f => f.Name).ToList();
        if (shipment.ShipmentDate == default)
            missing.Add(nameof(Shipment.ShipmentDate));
        if (missing.Count > 0)
            throw new ArgumentException($"Missing required fields: {string.Join(", ", missing)}.");

        var tooLong = fields.Where(f => f.Value.Length > MaxTextLength).Select(f => f.Name).ToList();
        if (tooLong.Count > 0)
            throw new ArgumentException(
                $"Fields must not exceed {MaxTextLength} characters: {string.Join(", ", tooLong)}.");

        RequireOneOf(nameof(Shipment.ShipmentType), shipment.ShipmentType, ShipmentTypes);
        RequireOneOf(nameof(Shipment.ShipmentStatus), shipment.ShipmentStatus, ShipmentStatuses);
        RequireOneOf(nameof(Shipment.ShippingMethod), shipment.ShippingMethod, ShippingMethods);
        RequireOneOf(nameof(Shipment.PaymentType), shipment.PaymentType, PaymentTypes);

        if (shipment.OrderId <= 0)
            throw new ArgumentException("OrderId must be greater than 0.");
        var date = AsUtc(shipment.ShipmentDate);
        if (date < MinShipmentDate || date >= MaxShipmentDate)
            throw new ArgumentException(
                $"ShipmentDate must be between {MinShipmentDate.Year} and {MaxShipmentDate.Year - 1}.");
    }

    /// <summary>Checks the number of items, every item id and amount, and that no item appears twice.</summary>
    private static void ValidateItems(IReadOnlyCollection<ShipmentItem> items)
    {
        if (items.Any(i => i is null))
            throw new ArgumentException("Items must not contain null.");
        if (items.Count > MaxItems)
            throw new ArgumentException($"A shipment can have at most {MaxItems} items.");
        if (items.Any(i => i.ItemId <= 0))
            throw new ArgumentException("Every item needs an itemId greater than 0.");
        if (items.Any(i => i.Amount <= 0 || i.Amount > MaxAmount))
            throw new ArgumentException($"Every item needs an amount between 1 and {MaxAmount}.");
        if (items.GroupBy(i => i.ItemId).Any(g => g.Count() > 1))
            throw new ArgumentException("An item can only appear once in a shipment.");
    }

    /// <summary>Checks that the value is one of the allowed values (case-sensitive).</summary>
    private static void RequireOneOf(string name, string value, string[] allowed)
    {
        if (!allowed.Contains(value))
            throw new ArgumentException($"{name} must be one of: {string.Join(", ", allowed)}.");
    }

    /// <summary>Treats dates without a time zone as UTC.</summary>
    private static DateTime AsUtc(DateTime date) => date.Kind switch
    {
        DateTimeKind.Unspecified => DateTime.SpecifyKind(date, DateTimeKind.Utc),
        DateTimeKind.Local => date.ToUniversalTime(),
        _ => date
    };
}
