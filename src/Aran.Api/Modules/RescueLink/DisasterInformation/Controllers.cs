using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.DisasterInformation;

[ApiController, Route("api/rescuelink")]
public class DisasterInformationController(AranDbContext db, IDisasterInformationService disasters) : ControllerBase
{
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
        var list = await db.PreparednessGuidance.AsNoTracking()
            .Include(x => x.DisasterInformation)
            .Where(x =>
                x.PublicationStatus == Models.PublicationStatus.Published &&
                x.VerificationStatus == Models.VerificationStatus.Verified &&
                (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) &&
                x.DisasterInformation!.PublicationStatus == Models.PublicationStatus.Published &&
                x.DisasterInformation.VerificationStatus == Models.VerificationStatus.Verified &&
                (x.DisasterInformation.ExpiresAt == null || x.DisasterInformation.ExpiresAt > DateTimeOffset.UtcNow))
            .ToListAsync(ct);
        return Ok(list.Select(DisasterResponseMapper.ToDto).ToList());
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
        return Ok(DisasterResponseMapper.ToDto(e));
    }
}
