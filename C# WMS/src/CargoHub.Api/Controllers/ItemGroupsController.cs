using CargoHub.Api.Data;
using CargoHub.Api.Models;
using CargoHub.Api.Services;
using CargoHub.Api.Validation;
using Microsoft.AspNetCore.Mvc;

namespace CargoHub.Api.Controllers;

/// HTTP endpoints for item groups; the logic is in ItemGroupsService.
[ApiController]
[Route("api/v2/item_groups")]
public class ItemGroupsController(ItemGroupsService itemGroupsService) : ControllerBase
{
    /// Returns one page of item groups.
    [HttpGet]
    [ProducesResponseType<PagedResult<ItemGroup>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<ItemGroup>>> GetItemGroups(
        [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        return Ok(await itemGroupsService.GetPageAsync(query.ToPageRequest(), cancellationToken));
    }

    /// Returns one item group.
    [HttpGet("{id:int}")]
    public async Task<ActionResult<ItemGroup>> GetItemGroup(int id, CancellationToken cancellationToken)
    {
        var itemGroup = await itemGroupsService.GetByIdAsync(id, cancellationToken);
        return itemGroup is null ? NotFound() : Ok(itemGroup);
    }

    /// Returns one page of the IDs of items in an item group.
    [HttpGet("{id:int}/items")]
    [ProducesResponseType<PagedResult<int>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<int>>> GetItemGroupItems(
        int id, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var items = await itemGroupsService.GetItemsAsync(id, query.ToPageRequest(), cancellationToken);
        return Ok(items);
    }

    /// Creates an item group.
    [HttpPost]
    public async Task<ActionResult<ItemGroup>> CreateItemGroup(
        ItemGroup itemGroup, CancellationToken cancellationToken)
    {
        try
        {
            var created = await itemGroupsService.CreateAsync(itemGroup, cancellationToken);
            return CreatedAtAction(nameof(GetItemGroup), new { id = created.Id }, created);
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// Updates an item group.
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateItemGroup(
        int id, ItemGroup itemGroup, CancellationToken cancellationToken)
    {
        try
        {
            return await itemGroupsService.UpdateAsync(id, itemGroup, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// Deletes an item group that is not referenced by items.
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteItemGroup(int id, CancellationToken cancellationToken)
    {
        try
        {
            return await itemGroupsService.DeleteAsync(id, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }
}