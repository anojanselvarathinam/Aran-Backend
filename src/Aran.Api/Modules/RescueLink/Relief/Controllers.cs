using System.Security.Claims;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

[ApiController, Route("api/rescuelink")]
public class ReliefController(AranDbContext db, IReliefWorkflowService workflow) : ControllerBase
{
    private string? Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
    private bool IsAdmin => User.IsInRole("Admin");

    private static ReliefRequest Make(ReliefRequestCreateDto dto, string owner)
    {
        var e = new ReliefRequest
        {
            OwnerId = owner,
            AffectedPersonCount = dto.AffectedPersonCount,
            Urgency = dto.Urgency,
            LocationDescription = dto.LocationDescription,
            Latitude = dto.Latitude,
            Longitude = dto.Longitude
        };
        foreach (var i in dto.Items)
            e.Items.Add(new() { Category = i.Category, ItemName = i.ItemName, Unit = i.Unit, Quantity = i.Quantity });
        e.StatusHistory.Add(new() { NewStatus = ReliefRequestStatus.Submitted, ChangedBy = owner, Note = "Request submitted" });
        return e;
    }

    [Authorize, HttpPost("relief-requests")]
    public async Task<IActionResult> Create(ReliefRequestCreateDto dto, CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } actor) return Unauthorized();
        var e = Make(dto, actor);
        db.ReliefRequests.Add(e);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(GetMineById), new { id = e.Id }, ReliefResponseMapper.ToUserDto(e));
    }

    [Authorize, HttpGet("relief-requests/me")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } actor) return Unauthorized();
        var list = await db.ReliefRequests.AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.StatusHistory)
            .Where(x => x.OwnerId == actor)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(ct);
        return Ok(list.Select(ReliefResponseMapper.ToUserDto).ToList());
    }

    [Authorize, HttpGet("relief-requests/{id:guid}")]
    public async Task<IActionResult> GetMineById(Guid id, CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } actor) return Unauthorized();
        var e = await db.ReliefRequests.AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.StatusHistory)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (IsAdmin) return Ok(ReliefResponseMapper.ToAdminDto(e));
        if (e.OwnerId != actor) return Forbid();
        return Ok(ReliefResponseMapper.ToUserDto(e));
    }

    [Authorize, HttpPatch("relief-requests/{id:guid}")]
    public async Task<IActionResult> Correct(Guid id, ReliefRequestCorrectionDto dto, CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } actor) return Unauthorized();
        var e = await db.ReliefRequests.Include(x => x.Items).Include(x => x.StatusHistory).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.OwnerId != actor) return Forbid();
        if (e.Status is not (ReliefRequestStatus.Submitted or ReliefRequestStatus.UnderReview))
            return Conflict("Corrections are allowed only before a final decision.");
        e.AffectedPersonCount = dto.AffectedPersonCount;
        e.Urgency = dto.Urgency;
        e.LocationDescription = dto.LocationDescription;
        e.Latitude = dto.Latitude;
        e.Longitude = dto.Longitude;
        db.ReliefRequestItems.RemoveRange(e.Items);
        e.Items.Clear();
        foreach (var i in dto.Items)
            e.Items.Add(new() { Category = i.Category, ItemName = i.ItemName, Unit = i.Unit, Quantity = i.Quantity });
        e.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(ReliefResponseMapper.ToUserDto(e));
    }

    [Authorize(Policy = "Admin"), HttpGet("admin/relief-requests")]
    public async Task<IActionResult> AdminList(
        [FromQuery] ReliefRequestStatus? status,
        [FromQuery] ReliefUrgency? urgency,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken ct)
    {
        var q = db.ReliefRequests.AsNoTracking().Include(x => x.Items).Include(x => x.StatusHistory).AsQueryable();
        if (status.HasValue) q = q.Where(x => x.Status == status);
        if (urgency.HasValue) q = q.Where(x => x.Urgency == urgency);
        if (from.HasValue) q = q.Where(x => x.CreatedAt >= from);
        if (to.HasValue) q = q.Where(x => x.CreatedAt < to);
        var list = await q.OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        return Ok(list.Select(ReliefResponseMapper.ToAdminDto).ToList());
    }

    [Authorize(Policy = "Admin"), HttpPatch("admin/relief-requests/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReliefReviewDto dto, CancellationToken ct)
    {
        var e = await db.ReliefRequests.Include(x => x.Items).Include(x => x.StatusHistory).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (ReliefRequestStatus.Submitted or ReliefRequestStatus.UnderReview))
            return Conflict("Request is no longer reviewable.");
        e.AdminNotes = dto.AdminNotes;
        if (e.Status == ReliefRequestStatus.Submitted)
            Transition(e, ReliefRequestStatus.UnderReview, "Review started");
        await db.SaveChangesAsync(ct);
        return Ok(ReliefResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPatch("admin/relief-requests/{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, ReliefStatusDto dto, CancellationToken ct)
    {
        var e = await db.ReliefRequests.Include(x => x.Items).Include(x => x.StatusHistory).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!workflow.CanTransition(e.Status, dto.Status))
            return Conflict("Invalid status transition.");
        Transition(e, dto.Status, dto.Note);
        await db.SaveChangesAsync(ct);
        return Ok(ReliefResponseMapper.ToAdminDto(e));
    }

    private void Transition(ReliefRequest e, ReliefRequestStatus next, string? note)
    {
        var previous = e.Status;
        e.Status = next;
        e.UpdatedAt = DateTimeOffset.UtcNow;
        var history = workflow.CreateHistory(e.Id, previous, next, Actor ?? "admin", note);
        db.ReliefRequestStatusHistory.Add(history);
        e.StatusHistory.Add(history);
    }
}
