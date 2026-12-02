using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using DisasterInfoEntity = Aran.Api.Modules.RescueLink.DisasterInformation.Models.DisasterInformation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.DisasterInformation;

[ApiController, Route("api/rescuelink")]
public class DisasterInformationController(AranDbContext db) : ControllerBase
{
    [HttpGet("disasters")]
    public async Task<IActionResult> List([FromQuery] string? category, CancellationToken ct) => Ok(await db.Disasters.AsNoTracking().Where(x => x.PublicationStatus == PublicationStatus.Published && x.VerificationStatus == VerificationStatus.Verified && (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) && (category == null || x.Category == category)).OrderByDescending(x => x.PublishedAt).ToListAsync(ct));

    [HttpGet("disasters/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) { var x = await db.Disasters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.PublicationStatus == PublicationStatus.Published && x.VerificationStatus == VerificationStatus.Verified && (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow), ct); return x is null ? NotFound() : Ok(x); }

    [HttpGet("preparedness")]
    public async Task<IActionResult> Preparedness(CancellationToken ct) => Ok(await db.PreparednessGuidance.AsNoTracking().Include(x => x.DisasterInformation).Where(x => x.PublicationStatus == PublicationStatus.Published && x.VerificationStatus == VerificationStatus.Verified && (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) && x.DisasterInformation!.PublicationStatus == PublicationStatus.Published && x.DisasterInformation.VerificationStatus == VerificationStatus.Verified && (x.DisasterInformation.ExpiresAt == null || x.DisasterInformation.ExpiresAt > DateTimeOffset.UtcNow)).ToListAsync(ct));

    [Authorize(Policy = "Admin"), HttpPost("admin/disasters")]
    public async Task<IActionResult> Create(DisasterInformationCreateDto dto, CancellationToken ct) { var now = DateTimeOffset.UtcNow; var e = new DisasterInfoEntity { TitleEnglish = dto.TitleEnglish, TitleSinhala = dto.TitleSinhala, TitleTamil = dto.TitleTamil, ContentEnglish = dto.ContentEnglish, ContentSinhala = dto.ContentSinhala, ContentTamil = dto.ContentTamil, Category = dto.Category, SourceAttribution = dto.SourceAttribution, ExpiresAt = dto.ExpiresAt, CreatedAt = now, UpdatedAt = now }; db.Disasters.Add(e); await db.SaveChangesAsync(ct); return CreatedAtAction(nameof(Get), new { id = e.Id }, e); }

    [Authorize(Policy = "Admin"), HttpPut("admin/disasters/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, DisasterInformationUpdateDto dto, CancellationToken ct) { var e = await db.Disasters.FindAsync([id], ct); if (e is null) return NotFound(); e.TitleEnglish = dto.TitleEnglish; e.TitleSinhala = dto.TitleSinhala; e.TitleTamil = dto.TitleTamil; e.ContentEnglish = dto.ContentEnglish; e.ContentSinhala = dto.ContentSinhala; e.ContentTamil = dto.ContentTamil; e.Category = dto.Category; e.SourceAttribution = dto.SourceAttribution; e.ExpiresAt = dto.ExpiresAt; e.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); return Ok(e); }

    [Authorize(Policy = "Admin"), HttpPatch("admin/disasters/{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, DisasterInformationStatusDto dto, CancellationToken ct) { var e = await db.Disasters.FindAsync([id], ct); if (e is null) return NotFound(); if (dto.PublicationStatus == PublicationStatus.Published && dto.VerificationStatus != VerificationStatus.Verified) return BadRequest("Only verified content can be published."); e.VerificationStatus = dto.VerificationStatus; e.PublicationStatus = dto.PublicationStatus; e.PublishedAt = dto.PublicationStatus == PublicationStatus.Published ? e.PublishedAt ?? DateTimeOffset.UtcNow : e.PublishedAt; e.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); return Ok(e); }
}
