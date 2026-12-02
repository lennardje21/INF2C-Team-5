using System.Globalization;
using CargoHub.Api.Auditing;
using CargoHub.Api.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace CargoHub.Api.Controllers;

// Open to every account at the API key level; only root and admin (and the superroot
// above them) may read the access audits, an admin only for its own warehouse.
[ApiController]
[Route("api/v2/access")]
public sealed class AccessController(AccessAuditService audits) : ControllerBase
{
    // Set by ApiKeyMiddleware for every request that reaches a controller.
    private ApiUser Caller => (ApiUser)HttpContext.Items[typeof(ApiUser)]!;

    /// <summary>
    /// Returns every logged request under /api from `from` up to and including `to` (dates
    /// as yyyy-MM-dd, UTC): which account called which endpoint when.
    /// </summary>
    // GET: api/v2/access/audits?from=2026-11-01&to=2026-11-30
    [HttpGet("audits")]
    [ProducesResponseType<AccessAuditReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AccessAuditReport>> GetAudits(
        [FromQuery] string? from,
        [FromQuery] string? to,
        CancellationToken cancellationToken = default)
    {
        if (Caller.Role is not (AccountRoles.Superroot or AccountRoles.Root or AccountRoles.Admin))
            return Problem(statusCode: StatusCodes.Status403Forbidden,
                detail: "Only a root or an admin may read the access audits.");

        Response.Headers.CacheControl = "no-store";
        if (!TryParseDay(from, out var fromDay) || !TryParseDay(to, out var toDay))
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "Give 'from' and 'to' as dates in the format yyyy-MM-dd.");
        if (fromDay > toDay)
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "'from' must be on or before 'to'.");

        var requests = await audits.GetAsync(Caller, fromDay, toDay, cancellationToken);
        return Ok(new AccessAuditReport(fromDay, toDay, requests.Count, requests));
    }

    private static bool TryParseDay(string? value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}

public sealed record AccessAuditReport(
    DateOnly From,
    DateOnly To,
    int TotalRequests,
    IReadOnlyList<AccessEntry> Requests);
