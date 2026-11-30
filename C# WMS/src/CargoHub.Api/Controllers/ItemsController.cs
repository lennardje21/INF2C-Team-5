using CargoHub.Api.Data;
using CargoHub.Api.Models;
using CargoHub.Api.Services;
using CargoHub.Api.Validation;
using Microsoft.AspNetCore.Mvc;

namespace CargoHub.Api.Controllers;

// HTTP endpoints for items; the logic is in ItemsService.
[ApiController]
[Route("api/v2/items")]
public class ItemsController(ItemsService itemsService) : ControllerBase
{
    // Returns one page of items.
    [HttpGet]
    [ProducesResponseType<PagedResult<Item>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<Item>>> GetItems(
        [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        return Ok(await itemsService.GetPageAsync(query.ToPageRequest(), cancellationToken));
    }

    // Returns one item.
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Item>> GetItem(int id, CancellationToken cancellationToken)
    {
        var item = await itemsService.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    // Returns one page of the inventory for an item at each location.
    [HttpGet("{id:int}/inventory")]
    [ProducesResponseType<PagedResult<Inventory>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<Inventory>>> GetItemInventory(
        int id, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var inventory = await itemsService.GetInventoryAsync(id, query.ToPageRequest(), cancellationToken);
        return inventory is null ? NotFound() : Ok(inventory);
    }

    // Returns the combined inventory quantities for an item.
    [HttpGet("{id:int}/inventory/totals")]
    public async Task<ActionResult<ItemInventoryTotals>> GetItemInventoryTotals(
        int id, CancellationToken cancellationToken)
    {
        var totals = await itemsService.GetInventoryTotalsAsync(id, cancellationToken);
        return totals is null ? NotFound() : Ok(totals);
    }

    // Creates an item.
    [HttpPost]
    public async Task<ActionResult<Item>> CreateItem(Item item, CancellationToken cancellationToken)
    {
        try
        {
            var created = await itemsService.CreateAsync(item, cancellationToken);
            return CreatedAtAction(nameof(GetItem), new { id = created.Id }, created);
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    // Updates an item's fields.
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateItem(
        int id, Item item, CancellationToken cancellationToken)
    {
        try
        {
            return await itemsService.UpdateAsync(id, item, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    // Deletes an item that is not referenced by other records.
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteItem(int id, CancellationToken cancellationToken)
    {
        try
        {
            return await itemsService.DeleteAsync(id, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }
}
