using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Common;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.Admin.Reports;

[ApiController, Authorize(Policy = "Admin"), Route("api/rescuelink/admin/reports")]
public class ReportsController(AranDbContext db, IReliefLogisticsGateway logistics) : ControllerBase
{
    [HttpGet("sos")]
    public IActionResult Sos() => Problem(
        detail: "SOS reporting is unavailable because this repository has no SOS database schema or approved Developer SOS reporting contract.",
        statusCode: StatusCodes.Status501NotImplemented,
        title: "Not Implemented");

    [HttpGet("relief")]
    public async Task<IActionResult> Relief(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] ReliefRequestStatus? status,
        [FromQuery] string? category,
        CancellationToken ct)
    {
        if (RescueLinkQueryRules.ValidateDateRange(from, to) is { } rangeError)
            return BadRequest(rangeError);

        var q = db.ReliefRequests.AsNoTracking().AsQueryable();
        if (from.HasValue) q = q.Where(x => x.CreatedAt >= from);
        if (to.HasValue) q = q.Where(x => x.CreatedAt < to);
        if (status.HasValue) q = q.Where(x => x.Status == status);
        if (category is not null) q = q.Where(x => x.Items.Any(i => i.Category == category));

        var filtered =
            from r in q
            join i in db.ReliefRequestItems.AsNoTracking() on r.Id equals i.ReliefRequestId
            where category == null || i.Category == category
            select new { r.Id, r.Status, i.Category, i.ItemName, i.Unit, i.Quantity };

        var itemSummary = await filtered
            .GroupBy(x => new { x.Category, x.ItemName, x.Unit })
            .Select(g => new ReliefItemSummaryDto(
                g.Key.Category,
                g.Key.ItemName,
                g.Key.Unit,
                g.Count(),
                g.Sum(x => x.Quantity)))
            .ToListAsync(ct);

        var statusSummary = await q.GroupBy(x => x.Status)
            .Select(g => new ReliefStatusSummaryDto(g.Key.ToString(), g.Count()))
            .ToListAsync(ct);

        return Ok(new ReliefReportDto(
            await q.CountAsync(ct),
            itemSummary,
            statusSummary,
            Notes: "requestedQuantity is the sum of request-line quantities only. Delivered quantities are unavailable until inventory/delivery integration is approved."));
    }

    [HttpGet("donations-deliveries")]
    public IActionResult DonationsDeliveries()
    {
        if (logistics.IsAvailable)
        {
            // Reserved for approved Developer 02 aggregation once a real gateway is registered.
            return Problem(
                detail: "Logistics gateway is registered but reporting contract is not yet implemented.",
                statusCode: StatusCodes.Status501NotImplemented,
                title: "Not Implemented");
        }

        return Problem(
            detail: "Donations and delivery reporting is unavailable because this repository has no donations, inventory allocation or deliveries database schema from Developer 02.",
            statusCode: StatusCodes.Status501NotImplemented,
            title: "Not Implemented");
    }
}
