using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Shelters;

[ApiController, Route("api/rescuelink")]
public class SheltersController(AranDbContext db) : ControllerBase
{
    [HttpGet("shelters")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var list = await db.Shelters.AsNoTracking()
            .Where(x => x.IsVerified && x.AvailablePlaces > 0)
            .Include(x => x.EvacuationGuidance)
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
            .ToListAsync(ct);
        return Ok(new EvacuationGuidanceListResponseDto(
            ShelterResponseMapper.SafetyDisclaimer,
            guidance.Select(ShelterResponseMapper.ToListItem).ToList()));
    }

    [Authorize(Policy = "Admin"), HttpPost("admin/shelters")]
    public async Task<IActionResult> Create(ShelterDto dto, CancellationToken ct)
    {
        if (dto.AvailablePlaces > dto.Capacity)
            return BadRequest("Available places cannot exceed capacity.");
        var e = new Shelter
        {
            Name = dto.Name,
            Address = dto.Address,
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            ContactName = dto.ContactName,
            ContactPhone = dto.ContactPhone,
            Capacity = dto.Capacity,
            AvailablePlaces = dto.AvailablePlaces,
            FacilitiesJson = JsonSerializer.Serialize(dto.Facilities),
            SourceAttribution = dto.SourceAttribution,
            IsVerified = dto.IsVerified
        };
        db.Shelters.Add(e);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = e.Id }, ShelterResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPut("admin/shelters/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ShelterDto dto, CancellationToken ct)
    {
        if (dto.AvailablePlaces > dto.Capacity)
            return BadRequest("Available places cannot exceed capacity.");
        var e = await db.Shelters.Include(x => x.EvacuationGuidance).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        e.Name = dto.Name;
        e.Address = dto.Address;
        e.Latitude = dto.Latitude;
        e.Longitude = dto.Longitude;
        e.ContactName = dto.ContactName;
        e.ContactPhone = dto.ContactPhone;
        e.Capacity = dto.Capacity;
        e.AvailablePlaces = dto.AvailablePlaces;
        e.FacilitiesJson = JsonSerializer.Serialize(dto.Facilities);
        e.SourceAttribution = dto.SourceAttribution;
        e.IsVerified = dto.IsVerified;
        e.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(ShelterResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPut("admin/shelters/{id:guid}/evacuation-guidance")]
    public async Task<IActionResult> SetGuidance(Guid id, EvacuationGuidanceDto dto, CancellationToken ct)
    {
        if (!await db.Shelters.AnyAsync(x => x.Id == id, ct)) return NotFound();
        var e = await db.EvacuationGuidance.FirstOrDefaultAsync(x => x.ShelterId == id, ct);
        if (e is null)
        {
            e = new EvacuationGuidance
            {
                ShelterId = id,
                ContentEnglish = dto.ContentEnglish,
                ContentSinhala = dto.ContentSinhala,
                ContentTamil = dto.ContentTamil,
                SourceAttribution = dto.SourceAttribution,
                IsVerified = dto.IsVerified
            };
            db.EvacuationGuidance.Add(e);
        }
        else
        {
            e.ContentEnglish = dto.ContentEnglish;
            e.ContentSinhala = dto.ContentSinhala;
            e.ContentTamil = dto.ContentTamil;
            e.SourceAttribution = dto.SourceAttribution;
            e.IsVerified = dto.IsVerified;
            e.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return Ok(ShelterResponseMapper.ToAdminGuidance(e));
    }
}
