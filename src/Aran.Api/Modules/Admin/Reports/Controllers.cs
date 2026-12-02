using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.Admin.Reports;

[ApiController, Authorize(Policy = "Admin"), Route("api/rescuelink/admin/reports")]
public class ReportsController(AranDbContext db) : ControllerBase
{
    [HttpGet("sos")]
    public IActionResult Sos() => Problem("SOS reporting is unavailable because this repository has no SOS database schema.", statusCode: StatusCodes.Status501NotImplemented);

    [HttpGet("relief")]
    public async Task<IActionResult> Relief([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] ReliefRequestStatus? status, [FromQuery] string? category, CancellationToken ct)
    {
        var q = db.ReliefRequests.AsNoTracking().AsQueryable(); if (from.HasValue) q = q.Where(x => x.CreatedAt >= from); if (to.HasValue) q = q.Where(x => x.CreatedAt < to); if (status.HasValue) q = q.Where(x => x.Status == status); if (category is not null) q = q.Where(x => x.Items.Any(i => i.Category == category));
        var filtered = from r in q join i in db.ReliefRequestItems.AsNoTracking() on r.Id equals i.ReliefRequestId where category == null || i.Category == category select new { r.Id, r.Status, r.Urgency, r.CreatedAt, i.Category, i.ItemName, i.Unit, i.Quantity };
        return Ok(new { requestCount = await q.CountAsync(ct), itemSummary = await filtered.GroupBy(x => new { x.Category, x.ItemName, x.Unit }).Select(g => new { g.Key.Category, g.Key.ItemName, g.Key.Unit, requestLines = g.Count(), requestedQuantity = g.Sum(x => x.Quantity) }).ToListAsync(ct), statusSummary = await q.GroupBy(x => x.Status).Select(g => new { status = g.Key.ToString(), count = g.Count() }).ToListAsync(ct) });
    }

    [HttpGet("donations-deliveries")]
    public IActionResult DonationsDeliveries() => Problem("Donations and delivery reporting is unavailable because this repository has no donations or deliveries database schema.", statusCode: StatusCodes.Status501NotImplemented);
}
