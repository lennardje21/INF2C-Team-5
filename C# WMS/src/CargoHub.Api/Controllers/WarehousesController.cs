using CargoHub.Api.Data;
using CargoHub.Api.Models;
using CargoHub.Api.Services;
using CargoHub.Api.Validation;
using Microsoft.AspNetCore.Mvc;

namespace CargoHub.Api.Controllers;

[ApiController]
[Route("api/v2/warehouses")]
public class WarehousesController(WarehousesService warehousesService) : ControllerBase
{
	// GET: api/v2/warehouses
    [HttpGet]
    [ProducesResponseType<PagedResult<Warehouse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<Warehouse>>> GetWarehouses(
        [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        return Ok(await warehousesService.GetPageAsync(query.ToPageRequest(), cancellationToken));
    }

	// GET: api/v2/warehouses/{id}
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Warehouse>> GetWarehouse(
        int id, CancellationToken cancellationToken)
    {
        var warehouse = await warehousesService.GetByIdAsync(id, cancellationToken);

        if (warehouse is null)
        {
            return NotFound();
        }

        return Ok(warehouse);
    }

	// GET: api/v2/warehouses/{id}/locations
    [HttpGet("{id:int}/locations")]
    [ProducesResponseType<PagedResult<Location>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<Location>>> GetWarehouseLocations(
        int id, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var locations = await warehousesService.GetLocationsAsync(id, query.ToPageRequest(), cancellationToken);

        if (locations is null)
        {
            return NotFound();
        }

        return Ok(locations);
    }

	// POST: api/v2/warehouses
    [HttpPost]
    public async Task<ActionResult<Warehouse>> CreateWarehouse(
        Warehouse warehouse, CancellationToken cancellationToken)
    {
        try
        {
            var created = await warehousesService.CreateAsync(warehouse, cancellationToken);

            return CreatedAtAction(nameof(GetWarehouse), new { id = created.Id }, created);
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

	// PUT: api/v2/warehouses/{id}
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateWarehouse(
        int id, Warehouse warehouse, CancellationToken cancellationToken)
    {
        try
        {
            return await warehousesService.UpdateAsync(id, warehouse, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }

	// DELETE: api/v2/warehouses/{id}
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteWarehouse(
        int id, CancellationToken cancellationToken)
    {
        try
        {
            return await warehousesService.DeleteAsync(id, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (ArgumentException e)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: e.Message);
        }
    }
}