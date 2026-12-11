using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Shelters;

[ApiController, Route("api/rescuelink")]
public class SheltersController(AranDbContext db, IShelterService shelters) : ControllerBase
{
    [HttpGet("shelters")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var list = await db.Shelters.AsNoTracking()
            .Where(x => x.IsVerified && x.AvailablePlaces > 0)
            .Include(x => x.EvacuationGuidance)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);
        return Ok(list.Select(ShelterResponseMapper.ToPublicDto).ToList());
    }

    [HttpGet("shelters/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var x = await db.Shelters.AsNoTracking()
            .Include(x => x.EvacuationGuidance)
            .FirstOrDefaultAsync(x => x.Id == id && x.IsVerified, ct);
        return x is null ? NotFound() : Ok(ShelterResponseMapper.ToPublicDto(x));
    }

    [HttpGet("evacuation-guidance")]
    public async Task<IActionResult> Guidance(CancellationToken ct)
    {
        var guidance = await db.EvacuationGuidance.AsNoTracking()
            .Include(x => x.Shelter)
            .Where(x => x.IsVerified && x.Shelter!.IsVerified)
            .OrderBy(x => x.Shelter!.Name)
            .ToListAsync(ct);
        return Ok(new EvacuationGuidanceListResponseDto(
            ShelterResponseMapper.SafetyDisclaimer,
            guidance.Select(ShelterResponseMapper.ToListItem).ToList()));
    }

    // Admin reads return verified, unverified, available and full shelters; public reads above stay restricted.
    [Authorize(Policy = "Admin"), HttpGet("admin/shelters")]
    public async Task<IActionResult> AdminList(CancellationToken ct)
    {
        var list = await db.Shelters.AsNoTracking()
            .Include(x => x.EvacuationGuidance)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .ToListAsync(ct);
        return Ok(list.Select(ShelterResponseMapper.ToAdminDto).ToList());
    }

    [Authorize(Policy = "Admin"), HttpGet("admin/shelters/{id:guid}")]
    public async Task<IActionResult> AdminGet(Guid id, CancellationToken ct)
    {
        var x = await db.Shelters.AsNoTracking()
            .Include(x => x.EvacuationGuidance)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return x is null ? NotFound() : Ok(ShelterResponseMapper.ToAdminDto(x));
    }

    [Authorize(Policy = "Admin"), HttpPost("admin/shelters")]
    public async Task<IActionResult> Create(ShelterDto dto, CancellationToken ct)
    {
        if (shelters.ValidateShelter(dto) is { } error) return BadRequest(error);
        var e = shelters.CreateEntity(dto, DateTimeOffset.UtcNow);
        db.Shelters.Add(e);
        await db.SaveChangesAsync(ct);
        // Unverified shelters are not publicly readable; Location uses admin resource id.
        return Created($"/api/rescuelink/admin/shelters/{e.Id}", ShelterResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPut("admin/shelters/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ShelterDto dto, CancellationToken ct)
    {
        if (shelters.ValidateShelter(dto) is { } error) return BadRequest(error);
        var e = await db.Shelters.Include(x => x.EvacuationGuidance).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        shelters.ApplyUpdate(e, dto, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        return Ok(ShelterResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPut("admin/shelters/{id:guid}/evacuation-guidance")]
    public async Task<IActionResult> SetGuidance(Guid id, EvacuationGuidanceDto dto, CancellationToken ct)
    {
        if (shelters.ValidateGuidance(dto) is { } error) return BadRequest(error);
        if (!await db.Shelters.AnyAsync(x => x.Id == id, ct)) return NotFound();

        var e = await db.EvacuationGuidance.FirstOrDefaultAsync(x => x.ShelterId == id, ct);
        var now = DateTimeOffset.UtcNow;
        if (e is null)
        {
            e = shelters.CreateGuidance(id, dto, now);
            db.EvacuationGuidance.Add(e);
        }
        else
        {
            shelters.ApplyGuidance(e, dto, now);
        }

        await db.SaveChangesAsync(ct);
        return Ok(ShelterResponseMapper.ToAdminGuidance(e));
    }
}
