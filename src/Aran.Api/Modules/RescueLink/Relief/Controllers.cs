using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Common;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

[ApiController, Route("api/rescuelink"), Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + ",Guest")]
public class ReliefController(
    AranDbContext db,
    IReliefWorkflowService workflow,
    IReliefRequestService requests,
    GuestService guests) : ControllerBase
{
    private string? Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
    private Guid? GuestId => Guid.TryParse(User.FindFirstValue("guest_id"), out var id) ? id : null;
    private bool IsAdmin => User.IsInRole("admin") || User.IsInRole("Admin");

    private static readonly HashSet<string> GuestEssentialCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Food",
        "Water",
        "Drinking Water"
    };

    [HttpPost("relief-requests")]
    public async Task<IActionResult> Create(ReliefRequestCreateDto dto, CancellationToken ct)
    {
        var actor = Actor;
        if (actor is not { Length: > 0 } && GuestId is null) return Unauthorized();
        if (requests.ValidateSubmission(dto) is { } error) return BadRequest(error);

        if (GuestId is not Guid guestId)
        {
            var userRequest = requests.CreateRequest(dto, actor, null, DateTimeOffset.UtcNow);
            db.ReliefRequests.Add(userRequest);
            await db.SaveChangesAsync(ct);
            return CreatedAtAction(nameof(GetMineById), new { id = userRequest.Id }, ReliefResponseMapper.ToUserDto(userRequest));
        }

        if (dto.Items.Any(item => !GuestEssentialCategories.Contains(item.Category)))
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Guest relief requests are currently limited to essential food and water.");

        var idempotencyKey = Request.Headers["Idempotency-Key"].ToString();
        var requestHash = CanonicalHash(dto);
        async Task<GuestAcceptance> Persist(AranDbContext context, CancellationToken token)
        {
            var guestRequest = requests.CreateRequest(dto, null, guestId, DateTimeOffset.UtcNow);
            context.ReliefRequests.Add(guestRequest);
            await context.SaveChangesAsync(token);
            return new(true, guestRequest.Id.ToString("D"));
        }

        try
        {
            var result = await guests.AcceptAsync(
                GuestAuthenticationHandler.ReadToken(Request),
                idempotencyKey,
                "rescuelink-relief",
                requestHash,
                GuestRequestKind.EssentialHumanitarian,
                Persist,
                ct);
            if (!result.Accepted || !Guid.TryParse(result.Reference, out var requestId))
                throw new InvalidOperationException("Accepted guest relief requests require a durable request reference.");

            var saved = await db.ReliefRequests.AsNoTracking()
                .Include(x => x.Items)
                .Include(x => x.StatusHistory)
                .SingleAsync(x => x.Id == requestId && x.OwnerGuestId == guestId, ct);
            var response = ReliefResponseMapper.ToUserDto(saved);
            return result.Replayed
                ? Ok(response)
                : CreatedAtAction(nameof(GetMineById), new { id = saved.Id }, response);
        }
        catch (GuestRequestException exception)
        {
            return Problem(statusCode: exception.Status, title: exception.Message);
        }
    }

    [HttpGet("relief-requests/me")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } && GuestId is null) return Unauthorized();
        var list = await MineQuery().AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.StatusHistory)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(ct);
        return Ok(list.Select(ReliefResponseMapper.ToUserDto).ToList());
    }

    [HttpGet("relief-requests/{id:guid}")]
    public async Task<IActionResult> GetMineById(Guid id, CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } && GuestId is null) return Unauthorized();
        var e = await db.ReliefRequests.AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.StatusHistory)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (IsAdmin) return Ok(ReliefResponseMapper.ToAdminDto(e));
        if (!IsOwner(e)) return Forbid();
        return Ok(ReliefResponseMapper.ToUserDto(e));
    }

    [HttpPatch("relief-requests/{id:guid}")]
    public async Task<IActionResult> Correct(Guid id, ReliefRequestCorrectionDto dto, CancellationToken ct)
    {
        if (Actor is not { Length: > 0 } && GuestId is null) return Unauthorized();
        if (requests.ValidateSubmission(dto) is { } validationError) return BadRequest(validationError);
        if (GuestId is not null && dto.Items.Any(item => !GuestEssentialCategories.Contains(item.Category)))
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Guest relief requests are currently limited to essential food and water.");
        var e = await db.ReliefRequests
            .Include(x => x.StatusHistory)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();

        var result = requests.ApplyCorrection(e, dto, Actor, GuestId, DateTimeOffset.UtcNow);
        if (result == "forbidden") return Forbid();
        if (result == "conflict") return Conflict("Corrections are allowed only before a final decision.");
        if (result is not null) return BadRequest(result);

        // Replace items via DbSet (not navigation Clear/RemoveRange) for provider-safe deletes.
        var existingItems = await db.ReliefRequestItems.Where(x => x.ReliefRequestId == e.Id).ToListAsync(ct);
        db.ReliefRequestItems.RemoveRange(existingItems);
        var replacement = dto.Items.Select(i => new ReliefRequestItem
        {
            ReliefRequestId = e.Id,
            Category = i.Category,
            ItemName = i.ItemName,
            Unit = i.Unit,
            Quantity = i.Quantity
        }).ToList();
        db.ReliefRequestItems.AddRange(replacement);
        e.Items = replacement;

        await db.SaveChangesAsync(ct);
        return Ok(ReliefResponseMapper.ToUserDto(e));
    }

    [Authorize(Policy = "Admin"), HttpGet("admin/relief-requests")]
    public async Task<IActionResult> AdminList(
        [FromQuery] ReliefRequestStatus? status,
        [FromQuery] ReliefUrgency? urgency,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int? take,
        CancellationToken ct)
    {
        if (RescueLinkQueryRules.ValidateDateRange(from, to) is { } rangeError)
            return BadRequest(rangeError);
        if (!RescueLinkQueryRules.TryNormalizePaging(take, out var pageSize, out var pageError))
            return BadRequest(pageError);

        var q = db.ReliefRequests.AsNoTracking().Include(x => x.Items).Include(x => x.StatusHistory).AsQueryable();
        if (status.HasValue) q = q.Where(x => x.Status == status);
        if (urgency.HasValue) q = q.Where(x => x.Urgency == urgency);
        if (from.HasValue) q = q.Where(x => x.CreatedAt >= from);
        if (to.HasValue) q = q.Where(x => x.CreatedAt < to);
        var list = await q.OrderByDescending(x => x.CreatedAt).Take(pageSize).ToListAsync(ct);
        return Ok(list.Select(ReliefResponseMapper.ToAdminDto).ToList());
    }

    [Authorize(Policy = "Admin"), HttpPatch("admin/relief-requests/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReliefReviewDto dto, CancellationToken ct)
    {
        var e = await db.ReliefRequests.Include(x => x.Items).Include(x => x.StatusHistory)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!workflow.CanReview(e.Status))
            return Conflict("Request is no longer reviewable.");
        e.AdminNotes = dto.AdminNotes;
        e.UpdatedAt = DateTimeOffset.UtcNow;
        if (e.Status == ReliefRequestStatus.Submitted)
            Transition(e, ReliefRequestStatus.UnderReview, "Review started");
        await db.SaveChangesAsync(ct);
        return Ok(ReliefResponseMapper.ToAdminDto(e));
    }

    [Authorize(Policy = "Admin"), HttpPatch("admin/relief-requests/{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, ReliefStatusDto dto, CancellationToken ct)
    {
        var e = await db.ReliefRequests.Include(x => x.Items).Include(x => x.StatusHistory)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status == dto.Status)
            return Conflict("Request is already in the requested status.");

        // Admin accepting a fresh request: record the review step first so the
        // request reaches Approved (and shows to donors) in one action.
        if (e.Status == ReliefRequestStatus.Submitted && dto.Status == ReliefRequestStatus.Approved)
            Transition(e, ReliefRequestStatus.UnderReview, "Review started");

        if (!workflow.CanTransition(e.Status, dto.Status))
            return Conflict("Invalid status transition.");

        // Fulfillment markers record administrative workflow only — not inventory/delivery proof.
        _ = workflow.IsFulfillmentMarker(dto.Status);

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

    private IQueryable<ReliefRequest> MineQuery() => db.ReliefRequests.Where(x =>
        (Actor != null && x.OwnerId == Actor && x.OwnerGuestId == null) ||
        (GuestId != null && x.OwnerGuestId == GuestId && x.OwnerId == null));

    private bool IsOwner(ReliefRequest request) =>
        (Actor is not null && request.OwnerId == Actor && request.OwnerGuestId is null) ||
        (GuestId is not null && request.OwnerGuestId == GuestId && request.OwnerId is null);

    private static string CanonicalHash(ReliefRequestCreateDto dto)
    {
        var payload = new
        {
            dto.AffectedPersonCount,
            dto.Urgency,
            LocationDescription = dto.LocationDescription.Trim(),
            dto.Latitude,
            dto.Longitude,
            Items = dto.Items.Select(item => new
            {
                Category = item.Category.Trim(),
                ItemName = item.ItemName.Trim(),
                Unit = item.Unit.Trim(),
                item.Quantity
            }).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload))));
    }
}
