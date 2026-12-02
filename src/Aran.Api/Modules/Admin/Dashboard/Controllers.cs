using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.Admin.Dashboard;

[ApiController, Authorize(Policy = "Admin"), Route("api/rescuelink/admin")]
public class DashboardController(AranDbContext db) : ControllerBase
{
    [HttpGet("dashboard/summary")]
    public async Task<IActionResult> Summary([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] ReliefRequestStatus? status, [FromQuery] string? category, CancellationToken ct)
    {
        var rq = db.ReliefRequests.AsNoTracking().AsQueryable(); if (from.HasValue) rq = rq.Where(x => x.CreatedAt >= from); if (to.HasValue) rq = rq.Where(x => x.CreatedAt < to);
        if (status.HasValue) rq = rq.Where(x => x.Status == status);
        if (category is not null) rq = rq.Where(x => x.Items.Any(i => i.Category == category));
        return Ok(new { reliefRequests = await rq.CountAsync(ct), reliefByStatus = await rq.GroupBy(x => x.Status).Select(g => new { status = g.Key.ToString(), count = g.Count() }).ToListAsync(ct), publishedDisasters = await db.Disasters.CountAsync(x => x.PublicationStatus == PublicationStatus.Published && x.VerificationStatus == VerificationStatus.Verified && (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow), ct), verifiedOpenShelters = await db.Shelters.CountAsync(x => x.IsVerified && x.AvailablePlaces > 0, ct), sos = (string?)null, unavailableDatasets = new[] { "SOS schema is not present in this repository." } });
    }
}
