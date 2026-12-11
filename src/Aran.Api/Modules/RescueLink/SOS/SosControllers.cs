using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Aran.Api.Modules.RescueLink.Sos;

[ApiController, Route("api/rescuelink/sos"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + ",Guest")]
public sealed class SosController(AranDbContext db, GuestService guests, TimeProvider clock, IOptions<EmergencyReceiverOptions> receiverOptions, IAuditLogWriter audit, ISosSmsSender smsSender) : ControllerBase
{
    private Guid? UserId => Guid.TryParse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && User.HasClaim(c => c.Type == "msid") ? id : null;
    private Guid? GuestId => Guid.TryParse(User.FindFirstValue("guest_id"), out var id) ? id : null;
    private string OwnerKey => UserId?.ToString("D") ?? GuestId?.ToString("D") ?? "";
    private DateTimeOffset Now => clock.GetUtcNow();

    [HttpPost]
    public async Task<IActionResult> Submit(SosSubmitDto dto, CancellationToken ct)
    {
        if (UserId is null && GuestId is null) return Unauthorized();
        if (dto.SelectedEmergencyContactIds is null || dto.GuestContacts is null) return BadRequest("Contact selections must be arrays.");
        if (UserId is not null && dto.GuestContacts.Count != 0 || GuestId is not null && (dto.SelectedEmergencyContactIds.Count != 0))
            return BadRequest("Use saved emergency contacts for registered accounts and inline contacts for Guests.");
        var normalizedContacts = new List<(Guid? Id, string Name, string Phone, string Type)>();
        foreach (var contact in dto.GuestContacts)
        {
            if (!TryNormalizePhone(contact.PhoneNumber, out var phone)) return BadRequest("Guest contact numbers must be valid mobile numbers.");
            normalizedContacts.Add((null, contact.Name.Trim(), phone, "Personal"));
        }

        var hash = CanonicalHash(dto, normalizedContacts);
        if (UserId is Guid registeredUserId)
        {
            var existing = await db.SosRequests.AsNoTracking().Include(x => x.Recipients)
                .SingleOrDefaultAsync(x => x.OwnerUserId == registeredUserId && x.ClientRequestId == dto.ClientRequestId, ct);
            if (existing is not null)
                return existing.CanonicalHash == hash ? Ok(ToSubmitResponse(existing, true)) : Conflict("clientRequestId was already used for a different SOS payload.");
            if (dto.SelectedEmergencyContactIds.Count > 0)
            {
                var selected = await db.EmergencyContacts.AsNoTracking()
                    .Where(x => x.UserId == registeredUserId && x.NotifyOnSos && dto.SelectedEmergencyContactIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.Name, x.PhoneNumber }).ToListAsync(ct);
                if (selected.Count != dto.SelectedEmergencyContactIds.Distinct().Count()) return BadRequest("One or more selected emergency contacts are unavailable or not enabled for SOS.");
                normalizedContacts.AddRange(selected.Select(x => ((Guid?)x.Id, x.Name, x.PhoneNumber, "Personal")));
            }
        }
        var now = Now;
        async Task<GuestAcceptance> Persist(AranDbContext context, CancellationToken token)
        {
            var request = CreateRequest(dto, hash, OwnerKey, now, normalizedContacts);
            context.SosRequests.Add(request);
            context.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = request.Id, EventType = "Submitted", NewValue = nameof(SosReviewStatus.AwaitingReview), ChangedBy = OwnerKey, ChangedAtUtc = now });
            audit.Stage(new(UserId, AuditModule.RescueLink, AuditAction.Created, AuditEntityType.SosRequest, request.Id), token);
            await context.SaveChangesAsync(token);
            return new(true, request.Id.ToString("D"));
        }

        try
        {
            if (GuestId is Guid guestId)
            {
                var token = Request.Headers.Authorization.ToString();
                token = token.StartsWith("Guest ", StringComparison.OrdinalIgnoreCase) ? token[6..] : "";
                var result = await guests.AcceptAsync(token, dto.ClientRequestId.ToString("D"), "sos", hash, GuestRequestKind.Sos, Persist, ct);
                var created = await db.SosRequests.Include(x => x.Recipients).SingleAsync(x => x.OwnerGuestId == guestId && x.ClientRequestId == dto.ClientRequestId, ct);
                if (!result.Replayed) await SendServerSmsAsync(created, ct);
                return Ok(ToSubmitResponse(created, result.Replayed));
            }

            var user = UserId!.Value;
            var request = CreateRequest(dto, hash, user.ToString("D"), now, normalizedContacts);
            request.OwnerUserId = user;
            db.SosRequests.Add(request);
            db.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = request.Id, EventType = "Submitted", NewValue = nameof(SosReviewStatus.AwaitingReview), ChangedBy = user.ToString("D"), ChangedAtUtc = now });
            audit.Stage(new(user, AuditModule.RescueLink, AuditAction.Created, AuditEntityType.SosRequest, request.Id), ct);
            await db.SaveChangesAsync(ct);
            await SendServerSmsAsync(request, ct);
            return StatusCode(StatusCodes.Status201Created, ToSubmitResponse(request, false));
        }
        catch (GuestRequestException error)
        {
            return Problem(statusCode: error.Status, title: error.Message);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var duplicate = await db.SosRequests.AsNoTracking().Include(x => x.Recipients).SingleOrDefaultAsync(x =>
                x.ClientRequestId == dto.ClientRequestId && ((UserId != null && x.OwnerUserId == UserId) || (GuestId != null && x.OwnerGuestId == GuestId)), ct);
            if (duplicate is not null)
                return duplicate.CanonicalHash == hash ? Ok(ToSubmitResponse(duplicate, true)) : Conflict("clientRequestId was already used for a different SOS payload.");
            throw;
        }
    }

    [HttpGet]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var query = MineQuery();
        var rows = await query.OrderByDescending(x => x.ServerReceivedAtUtc).Take(100).ToListAsync(ct);
        return Ok(rows.Select(ToUserResponse));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> MineById(Guid id, CancellationToken ct)
    {
        var request = await MineQuery().Include(x => x.Recipients).Include(x => x.History).SingleOrDefaultAsync(x => x.Id == id, ct);
        return request is null ? NotFound() : Ok(ToUserResponse(request));
    }

    [HttpGet("{id:guid}/history")]
    public async Task<IActionResult> History(Guid id, CancellationToken ct)
    {
        if (!await MineQuery().AnyAsync(x => x.Id == id, ct)) return NotFound();
        var history = await db.SosRequestHistory.AsNoTracking().Where(x => x.SosRequestId == id).OrderBy(x => x.ChangedAtUtc).ToListAsync(ct);
        return Ok(history.Select(x => new SosHistoryResponse(x.EventType, x.PreviousValue, x.NewValue, x.ChangedBy, x.Note, x.ChangedAtUtc)));
    }

    [HttpPatch("{id:guid}/communication-status")]
    public async Task<IActionResult> CommunicationStatus(Guid id, SosCommunicationStatusDto dto, CancellationToken ct)
    {
        if (dto.Target is not ("PersonalContacts" or "DemonstrationReceiver")) return BadRequest("Target must be PersonalContacts or DemonstrationReceiver.");
        if (dto.Status is not ("ComposerOpened" or "SubmittedByDevice" or "Failed"))
            return BadRequest("Status must report ComposerOpened, SubmittedByDevice or Failed; delivery confirmation is not supported by this backend.");
        var request = await db.SosRequests.SingleOrDefaultAsync(x => x.Id == id &&
            ((UserId != null && x.OwnerUserId == UserId) || (GuestId != null && x.OwnerGuestId == GuestId)), ct);
        if (request is null) return NotFound();
        var prior = dto.Target == "PersonalContacts" ? request.PersonalSmsStatus : request.DemonstrationSmsStatus;
        if (dto.Target == "PersonalContacts" && request.PersonalSmsStatus == "NoPersonalContactsSelected") return Conflict("No personal SOS contacts were selected.");
        if (dto.Target == "DemonstrationReceiver" && request.DemonstrationReceiverStatus == "NotConfigured") return Conflict("The project demonstration receiver is not configured.");
        if (prior == dto.Status) return Ok(new { request.Id, dto.Target, status = prior, source = "ClientReported" });
        if (prior is "SubmittedByDevice" or "Failed") return Conflict("The SMS status has already reached a terminal state.");
        if (dto.Status == "SubmittedByDevice" && prior != "ComposerOpened" && prior != "PreparedForDevice") return Conflict("Open the device SMS composer before reporting submission.");
        if (dto.Status == "ComposerOpened" && prior != "PreparedForDevice") return Conflict("The SMS payload is not prepared for this destination.");
        if (dto.Target == "PersonalContacts") request.PersonalSmsStatus = dto.Status;
        else request.DemonstrationSmsStatus = dto.Status;
        db.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = id, EventType = "DeviceSmsStatus", PreviousValue = prior, NewValue = dto.Status, ChangedBy = OwnerKey, Note = $"ClientReported:{dto.Target}", ChangedAtUtc = Now });
        audit.Stage(new(UserId, AuditModule.RescueLink, AuditAction.StatusChanged, AuditEntityType.SosRequest, id), ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { request.Id, dto.Target, status = dto.Status, source = "ClientReported" });
    }

    private IQueryable<SosRequest> MineQuery() => db.SosRequests.AsNoTracking().Where(x =>
        (UserId != null && x.OwnerUserId == UserId) || (GuestId != null && x.OwnerGuestId == GuestId));

    /// <summary>
    /// Sends the SOS SMS from the server (Twilio) to the rescue-team receiver and the selected personal contacts.
    /// An SMS failure never fails the SOS itself: the statuses record the outcome and the app falls back to the device SMS composer.
    /// </summary>
    private async Task SendServerSmsAsync(SosRequest request, CancellationToken ct)
    {
        if (!smsSender.IsConfigured) return;
        var message = TwilioSosSmsSender.BuildMessage(request);
        var changed = false;
        var receiver = receiverOptions.Value.PhoneNumber;
        if (!string.IsNullOrWhiteSpace(receiver))
        {
            var sent = await smsSender.SendAsync(NormalizeOptionalPhone(receiver)!, message, ct);
            changed = RecordSms(request, "DemonstrationReceiver", request.DemonstrationSmsStatus, sent ? "SentByServer" : "ServerSendFailed");
            request.DemonstrationSmsStatus = sent ? "SentByServer" : "ServerSendFailed";
        }
        if (request.Recipients.Count > 0)
        {
            var sentCount = 0;
            foreach (var phone in request.Recipients.Select(x => x.PhoneNumber).Distinct())
                if (await smsSender.SendAsync(phone, message, ct)) sentCount++;
            var status = sentCount > 0 ? "SentByServer" : "ServerSendFailed";
            changed = RecordSms(request, "PersonalContacts", request.PersonalSmsStatus, status);
            request.PersonalSmsStatus = status;
        }
        if (changed) await db.SaveChangesAsync(CancellationToken.None);
    }

    private bool RecordSms(SosRequest request, string target, string prior, string status)
    {
        db.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = request.Id, EventType = "ServerSmsStatus", PreviousValue = prior, NewValue = status, ChangedBy = "system", Note = $"Twilio:{target}", ChangedAtUtc = Now });
        return true;
    }

    private SosRequest CreateRequest(SosSubmitDto dto, string hash, string owner, DateTimeOffset now, List<(Guid? Id, string Name, string Phone, string Type)> contacts)
    {
        var request = new SosRequest
        {
            ClientRequestId = dto.ClientRequestId, OwnerUserId = UserId, OwnerGuestId = GuestId,
            CanonicalHash = hash, ReporterType = UserId is null ? nameof(SosReporterType.Guest) : nameof(SosReporterType.RegisteredUser),
            IsForSelf = dto.IsForSelf, AffectedPersonName = Clean(dto.AffectedPersonName),
            EmergencyCategory = Clean(dto.EmergencyCategory), Description = Clean(dto.Description), ReporterPhone = NormalizeOptionalPhone(dto.ReporterPhone),
            AffectedPersonPhone = NormalizeOptionalPhone(dto.AffectedPersonPhone), LocationDescription = Clean(dto.LocationDescription),
            NearbyLandmark = Clean(dto.NearbyLandmark), Latitude = dto.Latitude, Longitude = dto.Longitude,
            LocationAccuracyMeters = dto.LocationAccuracyMeters, LocationCapturedAtUtc = dto.LocationCapturedAtUtc,
            AffectedPeopleCount = dto.AffectedPeopleCount, Urgency = Clean(dto.Urgency), CreatedAtUtc = now, ServerReceivedAtUtc = now,
            PersonalSmsStatus = contacts.Count == 0 ? "NoPersonalContactsSelected" : "PreparedForDevice"
        };
        request.Recipients = contacts.Select(x => new SosAlertRecipient { SosRequestId = request.Id, EmergencyContactId = x.Id, DisplayName = x.Name, PhoneNumber = x.Phone, DestinationType = x.Type }).ToList();
        var receiver = receiverOptions.Value.PhoneNumber;
        request.DemonstrationReceiverStatus = string.IsNullOrWhiteSpace(receiver) ? "NotConfigured" : "ConfiguredForDevice";
        request.DemonstrationSmsStatus = string.IsNullOrWhiteSpace(receiver) ? "NotConfigured" : "PreparedForDevice";
        return request;
    }

    private SosSubmitResponse ToSubmitResponse(SosRequest request, bool replayed) => new(request.Id, request.ClientRequestId, request.ServerReceiptStatus,
        request.ServerReceivedAtUtc, request.ReviewStatus.ToString(), request.PersonalSmsStatus, request.DemonstrationReceiverStatus, request.DemonstrationSmsStatus,
        receiverOptions.Value.Label, string.IsNullOrWhiteSpace(receiverOptions.Value.PhoneNumber) ? null : NormalizeOptionalPhone(receiverOptions.Value.PhoneNumber),
        request.Recipients.Select(x => new SosRecipientDto(x.DisplayName, x.PhoneNumber)).ToArray(),
        $"SOS {request.Id:D}; {(request.Latitude is null ? "location unavailable" : $"{request.Latitude:F5},{request.Longitude:F5}")}; {request.LocationDescription ?? request.NearbyLandmark ?? "location unavailable"}", replayed);

    private object ToUserResponse(SosRequest request) => new
    {
        request.Id, request.ClientRequestId, request.IsForSelf, request.AffectedPersonName, request.EmergencyCategory, request.Description,
        request.ReporterPhone, request.AffectedPersonPhone, request.LocationDescription, request.NearbyLandmark, request.Latitude,
        request.Longitude, request.LocationAccuracyMeters, request.LocationCapturedAtUtc, request.AffectedPeopleCount, request.Urgency,
        reviewStatus = request.ReviewStatus.ToString(), request.ServerReceiptStatus, request.PersonalSmsStatus,
        request.DemonstrationReceiverStatus, request.DemonstrationSmsStatus, serverReceivedAtUtc = request.ServerReceivedAtUtc,
        personalSmsRecipients = request.Recipients.Select(x => new { x.DisplayName, x.PhoneNumber }),
        originalLocation = new { request.Latitude, request.Longitude },
        correctedLocation = request.CorrectedLatitude is null ? null : new { latitude = request.CorrectedLatitude, longitude = request.CorrectedLongitude },
        history = request.History.OrderBy(x => x.ChangedAtUtc).Select(x => new SosHistoryResponse(x.EventType, x.PreviousValue, x.NewValue, x.ChangedBy, x.Note, x.ChangedAtUtc))
    };

    private static string CanonicalHash(SosSubmitDto dto, List<(Guid? Id, string Name, string Phone, string Type)> contacts)
    {
        var value = new { dto.ClientRequestId, dto.IsForSelf, AffectedPersonName = Clean(dto.AffectedPersonName), EmergencyCategory = Clean(dto.EmergencyCategory), Description = Clean(dto.Description), ReporterPhone = NormalizeOptionalPhone(dto.ReporterPhone), AffectedPersonPhone = NormalizeOptionalPhone(dto.AffectedPersonPhone), LocationDescription = Clean(dto.LocationDescription), NearbyLandmark = Clean(dto.NearbyLandmark), dto.Latitude, dto.Longitude, dto.LocationAccuracyMeters, dto.LocationCapturedAtUtc, dto.AffectedPeopleCount, Urgency = Clean(dto.Urgency), SelectedEmergencyContactIds = dto.SelectedEmergencyContactIds.Distinct().Order().ToArray(), GuestContacts = contacts.Where(x => x.Id is null).OrderBy(x => x.Phone).ThenBy(x => x.Name).Select(x => new { x.Name, x.Phone }).ToArray() };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    }
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string? NormalizeOptionalPhone(string? phone) => string.IsNullOrWhiteSpace(phone) ? null : TryNormalizePhone(phone, out var value) ? value : phone.Trim();
    private static bool TryNormalizePhone(string phone, out string normalized)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length == 9 && digits[0] == '7') digits = "94" + digits;
        if (digits.Length == 10 && digits.StartsWith('0')) digits = "94" + digits[1..];
        if (digits.Length == 11 && digits.StartsWith('0')) digits = "94" + digits[1..];
        normalized = "+" + digits;
        return digits.Length is >= 10 and <= 15 && digits[0] != '0';
    }
}

[ApiController, Route("api/rescuelink/emergency-contacts"), Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EmergencyContactsController(AranDbContext db, TimeProvider clock, IAuditLogWriter audit) : ControllerBase
{
    private Guid? UserId => Guid.TryParse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && User.HasClaim(c => c.Type == "msid") ? id : null;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => UserId is not Guid id ? Unauthorized() :
        Ok(await db.EmergencyContacts.AsNoTracking().Where(x => x.UserId == id).OrderBy(x => x.Name)
            .Select(x => new EmergencyContactResponse(x.Id, x.Name, x.PhoneNumber, x.Relationship, x.NotifyOnSos)).ToListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Create(EmergencyContactDto dto, CancellationToken ct)
    {
        if (UserId is not Guid id) return Unauthorized();
        var validation = Validate(dto, out var normalized);
        if (validation is not null) return BadRequest(validation);
        if (await db.EmergencyContacts.AnyAsync(x => x.UserId == id && x.NormalizedPhoneNumber == normalized, ct)) return Conflict("That emergency contact number is already saved.");
        var now = clock.GetUtcNow();
        var contact = new EmergencyContact { UserId = id, Name = dto.Name.Trim(), PhoneNumber = normalized, NormalizedPhoneNumber = normalized, Relationship = dto.Relationship?.Trim(), NotifyOnSos = dto.NotifyOnSos, CreatedAtUtc = now, UpdatedAtUtc = now };
        db.EmergencyContacts.Add(contact);
        audit.Stage(new(id, AuditModule.RescueLink, AuditAction.Created, AuditEntityType.EmergencyContact, contact.Id), ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Conflict("That emergency contact number is already saved."); }
        return StatusCode(StatusCodes.Status201Created, Map(contact));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, EmergencyContactDto dto, CancellationToken ct)
    {
        if (UserId is not Guid userId) return Unauthorized();
        var contact = await db.EmergencyContacts.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (contact is null) return NotFound();
        var validation = Validate(dto, out var normalized);
        if (validation is not null) return BadRequest(validation);
        if (await db.EmergencyContacts.AnyAsync(x => x.UserId == userId && x.Id != id && x.NormalizedPhoneNumber == normalized, ct)) return Conflict("That emergency contact number is already saved.");
        contact.Name = dto.Name.Trim(); contact.PhoneNumber = normalized; contact.NormalizedPhoneNumber = normalized;
        contact.Relationship = dto.Relationship?.Trim(); contact.NotifyOnSos = dto.NotifyOnSos; contact.UpdatedAtUtc = clock.GetUtcNow();
        audit.Stage(new(userId, AuditModule.RescueLink, AuditAction.Updated, AuditEntityType.EmergencyContact, contact.Id), ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Conflict("That emergency contact number is already saved."); }
        return Ok(Map(contact));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (UserId is not Guid userId) return Unauthorized();
        var contact = await db.EmergencyContacts.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (contact is null) return NotFound();
        db.EmergencyContacts.Remove(contact);
        audit.Stage(new(userId, AuditModule.RescueLink, AuditAction.Deleted, AuditEntityType.EmergencyContact, contact.Id), ct);
        await db.SaveChangesAsync(ct); return NoContent();
    }

    private static string? Validate(EmergencyContactDto dto, out string phone)
    {
        var digits = new string(dto.PhoneNumber.Where(char.IsDigit).ToArray());
        if (digits.Length == 9 && digits[0] == '7') digits = "94" + digits;
        if (digits.Length == 10 && digits.StartsWith('0')) digits = "94" + digits[1..];
        phone = "+" + digits;
        return digits.Length is < 10 or > 15 || digits[0] == '0' ? "Enter a valid mobile number." : null;
    }
    private static EmergencyContactResponse Map(EmergencyContact x) => new(x.Id, x.Name, x.PhoneNumber, x.Relationship, x.NotifyOnSos);
}

[ApiController, Authorize(Policy = "Admin"), Route("api/admin/sos")]
public sealed class AdminSosController(AranDbContext db, TimeProvider clock, IAuditLogWriter audit) : ControllerBase
{
    private string AdminActor => User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] SosReviewStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100) return BadRequest("page must be positive and pageSize must be between 1 and 100.");
        var query = db.SosRequests.AsNoTracking().AsQueryable();
        if (status.HasValue) query = query.Where(x => x.ReviewStatus == status);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(x => x.ServerReceivedAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { page, pageSize, total, items = items.Select(AdminSummary) });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var item = await db.SosRequests.AsNoTracking().Include(x => x.History).SingleOrDefaultAsync(x => x.Id == id, ct);
        return item is null ? NotFound() : Ok(AdminDetail(item));
    }

    [HttpPatch("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, SosAdminReviewDto dto, CancellationToken ct)
    {
        if (!Enum.TryParse<SosReviewStatus>(dto.Status, ignoreCase: true, out var nextStatus) || !Enum.IsDefined(nextStatus)) return BadRequest("Invalid review status.");
        var request = await db.SosRequests.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request is null) return NotFound();
        var previous = request.ReviewStatus;
        if (previous == nextStatus) return Conflict("Request already has this review status.");
        if (previous == SosReviewStatus.Reviewed) return Conflict("Reviewed requests cannot be reopened through this endpoint.");
        request.ReviewStatus = nextStatus;
        db.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = id, EventType = "AdminReview", PreviousValue = previous.ToString(), NewValue = nextStatus.ToString(), ChangedBy = AdminActor, Note = dto.Note?.Trim(), ChangedAtUtc = clock.GetUtcNow() });
        audit.Stage(new(Guid.TryParse(AdminActor, out var reviewActor) ? reviewActor : null, AuditModule.RescueLink, AuditAction.StatusChanged, AuditEntityType.SosRequest, id), ct);
        await db.SaveChangesAsync(ct);
        return Ok(AdminDetail(request));
    }

    [HttpPatch("{id:guid}/location")]
    public async Task<IActionResult> CorrectLocation(Guid id, SosLocationCorrectionDto dto, CancellationToken ct)
    {
        var request = await db.SosRequests.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request is null) return NotFound();
        var previous = request.Latitude is null ? "No submitted coordinates" : $"{request.Latitude},{request.Longitude}";
        request.CorrectedLatitude = dto.Latitude; request.CorrectedLongitude = dto.Longitude;
        request.CorrectedByAdminId = Guid.TryParse(AdminActor, out var adminId) ? adminId : null;
        request.LocationCorrectedAtUtc = clock.GetUtcNow(); request.LocationCorrectionReason = dto.Reason.Trim();
        db.SosRequestHistory.Add(new SosRequestHistory { SosRequestId = id, EventType = "LocationCorrected", PreviousValue = previous, NewValue = $"{dto.Latitude},{dto.Longitude}", ChangedBy = AdminActor, Note = dto.Reason.Trim(), ChangedAtUtc = clock.GetUtcNow() });
        audit.Stage(new(Guid.TryParse(AdminActor, out var locationActor) ? locationActor : null, AuditModule.RescueLink, AuditAction.Updated, AuditEntityType.SosRequest, id), ct);
        await db.SaveChangesAsync(ct);
        return Ok(AdminDetail(request));
    }

    private static object AdminSummary(SosRequest x) => new { x.Id, x.ClientRequestId, x.ReporterType, x.IsForSelf, x.AffectedPersonName, x.EmergencyCategory, x.LocationDescription, x.NearbyLandmark, x.Latitude, x.Longitude, x.AffectedPeopleCount, x.Urgency, reviewStatus = x.ReviewStatus.ToString(), x.ServerReceiptStatus, x.PersonalSmsStatus, x.DemonstrationReceiverStatus, x.DemonstrationSmsStatus, x.ServerReceivedAtUtc };
    private static object AdminDetail(SosRequest x) => new { request = AdminSummary(x), x.Description, x.ReporterPhone, x.AffectedPersonPhone, x.LocationAccuracyMeters, x.LocationCapturedAtUtc, x.LocationCorrectionReason, x.CorrectedLatitude, x.CorrectedLongitude, x.LocationCorrectedAtUtc, history = x.History.OrderBy(h => h.ChangedAtUtc).Select(h => new SosHistoryResponse(h.EventType, h.PreviousValue, h.NewValue, h.ChangedBy, h.Note, h.ChangedAtUtc)) };
}
