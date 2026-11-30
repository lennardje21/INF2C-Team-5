using CargoHub.Api.Data;
using CargoHub.Api.Models;
using CargoHub.Api.Services;
using CargoHub.Api.Validation;
using Microsoft.AspNetCore.Mvc;

namespace CargoHub.Api.Controllers;

/// <summary>HTTP endpoints for shipments; the logic is in ShipmentsService.</summary>
[ApiController]
[Route("api/v2/shipments")]
public class ShipmentsController(ShipmentsService shipmentsService) : ControllerBase
{
    /// <summary>Returns one page of shipments with their items.</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<Shipment>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<Shipment>>> GetShipments(
        [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        return Ok(await shipmentsService.GetPageAsync(query.ToPageRequest(), cancellationToken));
    }

    /// <summary>Returns one shipment with its items.</summary>
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Shipment>> GetShipment(int id, CancellationToken cancellationToken)
    {
        var shipment = await shipmentsService.GetByIdAsync(id, cancellationToken);

        if (shipment is null)
        {
            return NotFound();
        }

        return Ok(shipment);
    }

    /// <summary>Returns one page with the order id of the shipment.</summary>
    [HttpGet("{id:int}/orders")]
    [ProducesResponseType<PagedResult<int>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<int>>> GetShipmentOrders(
        int id, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var orders = await shipmentsService.GetOrdersAsync(id, query.ToPageRequest(), cancellationToken);

        if (orders is null)
        {
            return NotFound();
        }

        return Ok(orders);
    }

    /// <summary>Returns one page of the items of the shipment.</summary>
    [HttpGet("{id:int}/items")]
    [ProducesResponseType<PagedResult<ShipmentItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<ShipmentItem>>> GetShipmentItems(
        int id, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var items = await shipmentsService.GetItemsAsync(id, query.ToPageRequest(), cancellationToken);

        if (items is null)
        {
            return NotFound();
        }

        return Ok(items);
    }

    /// <summary>Creates a shipment with its items.</summary>
    [HttpPost]
    public async Task<ActionResult<Shipment>> CreateShipment(Shipment shipment, CancellationToken cancellationToken)
    {
        try
        {
            var created = await shipmentsService.CreateAsync(shipment, cancellationToken);

            return CreatedAtAction(nameof(GetShipment), new { id = created.Id }, created);
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// <summary>Updates the shipment's fields, not its items.</summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateShipment(int id, Shipment shipment, CancellationToken cancellationToken)
    {
        try
        {
            return await shipmentsService.UpdateAsync(id, shipment, cancellationToken) ? NoContent() : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// <summary>Links the shipment to another order.</summary>
    [HttpPut("{id:int}/orders")]
    public async Task<IActionResult> UpdateShipmentOrders(int id, List<int> orderIds, CancellationToken cancellationToken)
    {
        try
        {
            return await shipmentsService.UpdateOrdersAsync(id, orderIds, cancellationToken) ? NoContent() : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// <summary>Replaces the items of the shipment.</summary>
    [HttpPut("{id:int}/items")]
    public async Task<IActionResult> UpdateShipmentItems(int id, List<ShipmentItem> items, CancellationToken cancellationToken)
    {
        try
        {
            return await shipmentsService.UpdateItemsAsync(id, items, cancellationToken) ? NoContent() : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

    /// <summary>Deletes the shipment and its items.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteShipment(int id, CancellationToken cancellationToken)
    {
        return await shipmentsService.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();
    }
}
