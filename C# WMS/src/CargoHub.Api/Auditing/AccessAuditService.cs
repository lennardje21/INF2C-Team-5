using CargoHub.Api.Authentication;
using CargoHub.Api.Data;

namespace CargoHub.Api.Auditing;

// Reads the access log for GET /api/v2/access/audits, limited to what the caller may see.
public sealed class AccessAuditService(AccessLog log, MySqlConnectionFactory factory)
{
    // Root and superroot see every line; an admin only the lines of accounts in its own
    // warehouse (not the lines without an account, which belong to no warehouse).
    public async Task<List<AccessEntry>> GetAsync(
        ApiUser caller, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var entries = await log.ReadAsync(from, to, cancellationToken);
        if (caller.Role != AccountRoles.Admin)
            return entries;

        var accounts = await GetWarehouseAccountsAsync(caller.WarehouseId, cancellationToken);
        return entries.Where(e => e.Account is { } id && accounts.Contains(id)).ToList();
    }

    // Every account in the warehouse, deleted ones included: their past calls stay visible.
    private async Task<HashSet<int>> GetWarehouseAccountsAsync(
        int? warehouseId, CancellationToken cancellationToken)
    {
        var ids = new HashSet<int>();
        if (warehouseId is null)
            return ids;

        await using var connection = await factory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT `id` FROM `account` WHERE `warehouse_id` = @warehouse";
        command.Parameters.AddWithValue("@warehouse", warehouseId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            ids.Add(reader.GetInt32(0));
        return ids;
    }
}
