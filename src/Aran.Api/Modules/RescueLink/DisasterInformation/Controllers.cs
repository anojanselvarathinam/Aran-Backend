using System.Security.Claims;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.DisasterInformation;

[ApiController, Route("api/rescuelink")]
public class DisasterInformationController(AranDbContext db, IDisasterInformationService disasters, IModuleAudit audit) : ControllerBase
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown";

    [HttpGet("disasters")]
    public async Task<IActionResult> List([FromQuery] string? category, CancellationToken ct)
    {
        var q = disasters.ActivePublishedQuery(db.Disasters.AsNoTracking());
        if (category is not null) q = q.Where(x => x.Category == category);
        var list = await q.OrderByDescending(x => x.PublishedAt).ToListAsync(ct);
        return Ok(list.Select(DisasterResponseMapper.ToDto).ToList());
    }

    [HttpGet("disasters/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var x = await disasters.ActivePublishedQuery(db.Disasters.AsNoTracking())
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return x is null ? NotFound() : Ok(DisasterResponseMapper.ToDto(x));
    }

    [HttpGet("preparedness")]
    public async Task<IActionResult> Preparedness(CancellationToken ct)
    {
        // Read-only in the assigned 23-route set. Create/update/status management endpoints
        // require explicit scope approval before addition.
        var list = await disasters.ActivePublishedPreparednessQuery(
                db.PreparednessGuidance.AsNoTracking().Include(x => x.DisasterInformation))
            .ToListAsync(ct);
        return Ok(list.Select(DisasterResponseMapper.ToDto).ToList());
    }

    // Admin reads return every publication, verification and expiry state; public reads above stay restricted.
    [Authorize(Policy = "Admin"), HttpGet("admin/disasters")]
    public async Task<IActionResult> AdminList([FromQuery] string? category, CancellationToken ct)
    {
        var q = db.Disasters.AsNoTracking();
        if (category is not null) q = q.Where(x => x.Category == category);
        var list = await q.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        return Ok(list.Select(DisasterResponseMapper.ToDto).ToList());
    }

    [Authorize(Policy = "Admin"), HttpGet("admin/disasters/{id:guid}")]
    public async Task<IActionResult> AdminGet(Guid id, CancellationToken ct)
    {
        var x = await db.Disasters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return x is null ? NotFound() : Ok(DisasterResponseMapper.ToDto(x));
    }

    [Authorize(Policy = "Admin"), HttpPost("admin/disasters")]
    public async Task<IActionResult> Create(DisasterInformationCreateDto dto, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (disasters.ValidateExpiry(dto.ExpiresAt, now) is { } expiryError)
            return BadRequest(expiryError);

        var e = disasters.CreateEntity(dto, now);
        db.Disasters.Add(e);
        await db.SaveChangesAsync(ct);
        audit.Record("DisasterInformation", "Create", Actor, e.Id.ToString());

        // Draft records are not publicly readable; Location points at the admin resource id, not GET /disasters/{id}.
        return Created($"/api/rescuelink/admin/disasters/{e.Id}", DisasterResponseMapper.ToDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPut("admin/disasters/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, DisasterInformationUpdateDto dto, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (disasters.ValidateExpiry(dto.ExpiresAt, now) is { } expiryError)
            return BadRequest(expiryError);

        var e = await db.Disasters.FindAsync([id], ct);
        if (e is null) return NotFound();
        disasters.ApplyUpdate(e, dto, now);
        await db.SaveChangesAsync(ct);
        return Ok(DisasterResponseMapper.ToDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPatch("admin/disasters/{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, DisasterInformationStatusDto dto, CancellationToken ct)
    {
        var e = await db.Disasters.FindAsync([id], ct);
        if (e is null) return NotFound();
        if (disasters.ApplyStatus(e, dto, DateTimeOffset.UtcNow) is { } error)
            return BadRequest(error);
        await db.SaveChangesAsync(ct);
        audit.Record("DisasterInformation", "Status", Actor, e.Id.ToString(),
            $"{dto.VerificationStatus}/{dto.PublicationStatus}");
        return Ok(DisasterResponseMapper.ToDto(e));
    }
}
