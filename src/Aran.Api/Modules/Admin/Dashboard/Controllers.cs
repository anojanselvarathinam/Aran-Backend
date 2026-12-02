using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Common;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.Admin.Dashboard;

[ApiController, Authorize(Policy = "Admin"), Route("api/rescuelink/admin")]
public class DashboardController(AranDbContext db) : ControllerBase
{
    [HttpGet("dashboard/summary")]
    public async Task<IActionResult> Summary(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] ReliefRequestStatus? status,
        [FromQuery] string? category,
        CancellationToken ct)
    {
        if (RescueLinkQueryRules.ValidateDateRange(from, to) is { } rangeError)
            return BadRequest(rangeError);

        var rq = db.ReliefRequests.AsNoTracking().AsQueryable();
        if (from.HasValue) rq = rq.Where(x => x.CreatedAt >= from);
        if (to.HasValue) rq = rq.Where(x => x.CreatedAt < to);
        if (status.HasValue) rq = rq.Where(x => x.Status == status);
        if (category is not null) rq = rq.Where(x => x.Items.Any(i => i.Category == category));

        var reliefRequests = await rq.CountAsync(ct);
        var reliefByStatus = await rq.GroupBy(x => x.Status)
            .Select(g => new StatusCountDto(g.Key.ToString(), g.Count()))
            .ToListAsync(ct);

        // Disaster and shelter aggregates are operational snapshots and intentionally ignore relief filters.
        var publishedDisasters = await db.Disasters.CountAsync(x =>
            x.PublicationStatus == PublicationStatus.Published &&
            x.VerificationStatus == VerificationStatus.Verified &&
            (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow), ct);

        var verifiedOpenShelters = await db.Shelters.CountAsync(x =>
            x.IsVerified && x.AvailablePlaces > 0, ct);

        return Ok(new DashboardSummaryDto(
            reliefRequests,
            reliefByStatus,
            publishedDisasters,
            verifiedOpenShelters,
            Sos: null,
            UnavailableDatasets: ["SOS schema is not present in this repository."],
            Notes: "from/to/status/category filters apply to relief aggregates only. Disaster and shelter counts are unfiltered operational totals. sos remains null until an approved SOS schema is integrated."));
    }
}
