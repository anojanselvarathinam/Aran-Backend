using System.Data;
using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class BookingProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class BookingService(AranDbContext db, ProviderAvailabilityStore providerStore,
    IProviderJobState jobs, IHttpContextAccessor context, TimeProvider clock, JobLifecycle jobLifecycle,
    NotificationService? notifications = null, AuditLogService? audit = null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<BookingResponse> CreateAsync(BookingWriteRequest request, CancellationToken ct)
    {
        var actor = await ActorAsync(false, ct);
        ValidateWrite(request);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await providerStore.LockAsync(request.ProviderId!.Value, ct)
            ?? throw new BookingProblem(400, "Provider is not eligible.");
        await EnsureEligibleAsync(provider, actor, request.ServiceId!.Value,
            request.CustomerLatitude!.Value, request.CustomerLongitude!.Value,
            request.BookingType == BookingTypes.Instant ? clock.GetUtcNow() : new DateTimeOffset(request.PreferredAtUtc!.Value), ct);
        var (labourCharge, labourPriceVersion) = await ConfirmLabourPriceAsync(request, request.ServiceId.Value, ct);
        var now = Now;
        var rate = await ConsentedRateAsync(request.TransportRateConsentVersion, ct);
        var booking = new Booking
        {
            BookingId = Guid.NewGuid(), CustomerUserId = actor, ProviderId = provider.ProviderId,
            ServiceId = request.ServiceId.Value, WorkDescription = request.WorkDescription!.Trim(),
            AgreedLabourChargeLkr = labourCharge, LabourPriceVersionId = labourPriceVersion,
            CustomerLatitude = request.CustomerLatitude.Value, CustomerLongitude = request.CustomerLongitude.Value,
            PreferredAtUtc = request.BookingType == BookingTypes.Instant
                ? now.AddTicks(10) : request.PreferredAtUtc!.Value,
            BookingType = ClassifyType(request, now), CreatedAtUtc = now, UpdatedAtUtc = now,
            AgreedTransportRateLkrPerKm = rate?.RateLkrPerKm,
            TransportRateConsentVersion = rate?.Version
        };
        db.Bookings.Add(booking);
        Record(booking, null, BookingStatuses.Pending, actor, null, now);
        Notify(provider.UserId, NotificationType.NearFixBookingRequested, booking.BookingId, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    public async Task<BookingResponse> ReadAsync(Guid id, bool providerView, CancellationToken ct)
    {
        var actor = await ActorAsync(providerView, ct);
        var booking = await OwnedAsync(id, actor, providerView, ct);
        await ExpireIfDueAsync(booking, ct);
        return (await WithNamesAsync([ToResponse(booking)], ct, providerView))[0];
    }

    public async Task<BookingPage> ListAsync(bool providerView, int page, int pageSize, string? status, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        ValidateStatusFilter(status);
        var actor = await ActorAsync(providerView, ct);
        var providerId = providerView ? await ProviderIdAsync(actor, ct) : Guid.Empty;
        await ExpireOwnedAsync(actor, providerId, providerView, ct);
        var query = Scope(actor, providerId, providerView);
        if (status is not null) query = query.Where(x => x.Status == status);
        var rows = await query.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.BookingId).Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(await WithNamesAsync(rows.Select(ToResponse).ToArray(), ct, providerView), page, pageSize);
    }

    public async Task<BookingDashboard> DashboardAsync(bool providerView, CancellationToken ct)
    {
        var actor = await ActorAsync(providerView, ct);
        var providerId = providerView ? await ProviderIdAsync(actor, ct) : Guid.Empty;
        await ExpireOwnedAsync(actor, providerId, providerView, ct);
        var counts = await Scope(actor, providerId, providerView).AsNoTracking()
            .GroupBy(x => x.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToArrayAsync(ct);
        int Count(string status) => counts.FirstOrDefault(x => x.Status == status)?.Count ?? 0;
        return new(Count(BookingStatuses.Pending), Count(BookingStatuses.Accepted),
            Count(BookingStatuses.Rejected), Count(BookingStatuses.Cancelled), Count(BookingStatuses.Expired),
            Count(BookingStatuses.Terminated));
    }

    public async Task<BookingResponse> EditAsync(Guid id, BookingWriteRequest request, CancellationToken ct)
    {
        var actor = await ActorAsync(false, ct);
        ValidateWrite(request);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await OwnedAsync(id, actor, false, ct);
        var provider = await providerStore.LockAsync(booking.ProviderId, ct)
            ?? throw new BookingProblem(409, "Provider is unavailable.");
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status != BookingStatuses.Pending || request.ProviderId != booking.ProviderId)
            throw new BookingProblem(409, "Only a pending booking may be edited; provider cannot change.");
        await EnsureEligibleAsync(provider, actor, request.ServiceId!.Value,
            request.CustomerLatitude!.Value, request.CustomerLongitude!.Value,
            request.BookingType == BookingTypes.Instant ? clock.GetUtcNow() : new DateTimeOffset(request.PreferredAtUtc!.Value), ct);
        var (labourCharge, labourPriceVersion) = await ConfirmLabourPriceAsync(request, request.ServiceId.Value, ct);
        booking.ServiceId = request.ServiceId.Value;
        booking.AgreedLabourChargeLkr = labourCharge;
        booking.LabourPriceVersionId = labourPriceVersion;
        booking.WorkDescription = request.WorkDescription!.Trim();
        booking.CustomerLatitude = request.CustomerLatitude.Value;
        booking.CustomerLongitude = request.CustomerLongitude.Value;
        booking.PreferredAtUtc = request.BookingType == BookingTypes.Instant
            ? Now.AddTicks(10) : request.PreferredAtUtc!.Value;
        booking.BookingType = ClassifyType(request, Now);
        var rate = await ConsentedRateAsync(request.TransportRateConsentVersion, ct);
        booking.AgreedTransportRateLkrPerKm = rate?.RateLkrPerKm;
        booking.TransportRateConsentVersion = rate?.Version;
        booking.UpdatedAtUtc = Now;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    public async Task<BookingResponse> AcceptAsync(Guid id, CancellationToken ct)
    {
        var actor = await ActorAsync(true, ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await OwnedAsync(id, actor, true, ct);
        var provider = await providerStore.LockAsync(booking.ProviderId, ct)
            ?? throw new BookingProblem(409, "Provider is unavailable.");
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status != BookingStatuses.Pending) throw new BookingProblem(409, "Booking is not pending.");
        if (booking.BookingType == BookingTypes.Legacy)
            throw new BookingProblem(409, "Legacy booking requires customer review before acceptance.");
        if (booking.BookingType != BookingTypes.Instant && booking.PreferredAtUtc <= Now)
            throw new BookingProblem(409, "Scheduled service time has passed.");
        // Serialize acceptance with Admin rate updates when a setting exists.
        var currentRate = db.Database.IsNpgsql()
            ? (await db.TransportSettings.FromSqlInterpolated(
                $"SELECT * FROM nearfix.transport_settings WHERE setting_id = {TransportSettingService.SettingId} FOR UPDATE")
                .AsNoTracking().ToListAsync(ct)).SingleOrDefault()
            : await db.TransportSettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.SettingId == TransportSettingService.SettingId, ct);
        if (currentRate is not null && booking.TransportRateConsentVersion != currentRate.Version)
            throw new BookingProblem(409, "Transport rate changed; customer must renew consent by editing the pending booking.");
        await EnsureEligibleAsync(provider, booking.CustomerUserId, booking.ServiceId,
            booking.CustomerLatitude, booking.CustomerLongitude,
            booking.BookingType == BookingTypes.Instant ? clock.GetUtcNow() : new DateTimeOffset(DateTime.SpecifyKind(booking.PreferredAtUtc, DateTimeKind.Utc)), ct);
        var now = Now;
        Transition(booking, BookingStatuses.Accepted, actor, null, now);
        var (window, reminder) = booking.BookingType switch
        {
            BookingTypes.Advance => (TimeSpan.FromHours(2), (TimeSpan?)TimeSpan.FromMinutes(15)),
            BookingTypes.SameDay => (TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(10)),
            _ => (TimeSpan.FromMinutes(5), null)
        };
        var deadline = now.Add(window);
        if (booking.BookingType != BookingTypes.Instant && deadline > booking.PreferredAtUtc)
            deadline = booking.PreferredAtUtc;
        booking.CancellationDeadlineAtUtc = deadline;
        booking.CancellationReminderAtUtc = reminder is TimeSpan lead ? deadline.Subtract(lead) : null;
        await jobLifecycle.CreateAsync(booking, actor, now, ct);
        Notify(booking.CustomerUserId, NotificationType.NearFixBookingAccepted, booking.BookingId, ct);
        var others = await db.Bookings.Where(x => x.ProviderId == provider.ProviderId
            && x.BookingId != id && x.Status == BookingStatuses.Pending).ToArrayAsync(ct);
        foreach (var other in others)
        {
            if (!ExpireIfDue(other, now))
                Transition(other, BookingStatuses.Rejected, null,
                    "Provider accepted another booking.", now);
            if (other.Status == BookingStatuses.Rejected)
                Notify(other.CustomerUserId, NotificationType.NearFixBookingRejected, other.BookingId, ct);
        }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    public async Task<BookingResponse> RejectAsync(Guid id, string? reason, CancellationToken ct)
    {
        var actor = await ActorAsync(true, ct);
        var cleanReason = ValidateReason(reason);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await OwnedAsync(id, actor, true, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status != BookingStatuses.Pending) throw new BookingProblem(409, "Booking is not pending.");
        Transition(booking, BookingStatuses.Rejected, actor, cleanReason, Now);
        Notify(booking.CustomerUserId, NotificationType.NearFixBookingRejected, booking.BookingId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    public async Task<BookingResponse> CancelAsync(Guid id, string? reason, CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await db.Bookings.SingleOrDefaultAsync(x => x.BookingId == id, ct)
            ?? throw new BookingProblem(404, "Booking not found.");
        var provider = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        var customer = booking.CustomerUserId == actor && await HasRoleAsync(actor, "normal_user", "shared", ct);
        var assignedProvider = provider?.UserId == actor && await HasRoleAsync(actor, "service_provider", "nearfix", ct);
        if (!customer && !assignedProvider) throw new BookingProblem(404, "Booking not found.");
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status == BookingStatuses.Cancelled) return ToResponse(booking);
        if (booking.Status != BookingStatuses.Accepted && !(customer && booking.Status == BookingStatuses.Pending))
            throw new BookingProblem(409, "Booking cannot be cancelled.");
        var now = Now;
        if (booking.Status == BookingStatuses.Accepted && await NeedsAdminCancellationAsync(booking, now, ct))
            throw new BookingProblem(409,
                "The cancellation period has ended. Send a cancellation request with a reason for Admin review.");
        var mandatoryReason = assignedProvider || booking.ArrivalVerified
            || booking.Status == BookingStatuses.Accepted && booking.CancellationDeadlineAtUtc is null
            || booking.CancellationDeadlineAtUtc <= now;
        var cleanReason = mandatoryReason || reason is not null ? ValidateReason(reason) : null;
        if (booking.Status == BookingStatuses.Accepted)
            await CancelAcceptedJobAsync(booking, actor, now, ct);
        Transition(booking, BookingStatuses.Cancelled, actor, cleanReason, now);
        booking.CancelledByUserId = actor;
        // Billing requires confirmed arrival and an approved one-way road distance.
        // No road-distance source is configured, so a claim remains non-chargeable.
        booking.TransportChargeEligible = false;
        Notify(customer ? provider!.UserId : booking.CustomerUserId,
            NotificationType.NearFixBookingCancelled, booking.BookingId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    /// <summary>
    /// After the cancellation deadline, or once the provider has reported arrival, a booking can
    /// only be cancelled through an Admin-reviewed request.
    /// </summary>
    private async Task<bool> NeedsAdminCancellationAsync(Booking booking, DateTime now, CancellationToken ct)
    {
        if (booking.CancellationDeadlineAtUtc is not DateTime deadline || deadline <= now
            || booking.ArrivalVerified) return true;
        return await db.ArrivalReports.AnyAsync(x => x.Job.BookingId == booking.BookingId
            && x.Status != ArrivalStatuses.Disputed, ct);
    }

    private async Task CancelAcceptedJobAsync(Booking booking, Guid actor, DateTime now, CancellationToken ct)
    {
        var job = await db.Jobs.SingleOrDefaultAsync(x => x.BookingId == booking.BookingId, ct)
            ?? throw new BookingProblem(409, "Accepted booking has no job.");
        if (job.Status != JobStatuses.Pending)
            throw new BookingProblem(409, "Work has started; normal cancellation is unavailable.");
        jobLifecycle.Transition(job, JobStatuses.Pending, JobStatuses.Cancelled, actor, now);
        var activeRequests = await db.StartWorkRequests.Where(x => x.JobId == job.JobId
            && x.Status == StartWorkRequestStatuses.Pending).ToArrayAsync(ct);
        foreach (var request in activeRequests)
        {
            request.Status = StartWorkRequestStatuses.Cancelled;
            request.UpdatedAtUtc = now;
            request.ResolvedByUserId = actor;
            request.Reason = "Booking cancelled.";
            db.StartWorkRequestHistory.Add(new StartWorkRequestHistory { HistoryId = Guid.NewGuid(),
                RequestId = request.RequestId, PreviousStatus = StartWorkRequestStatuses.Pending,
                NewStatus = StartWorkRequestStatuses.Cancelled, ActorUserId = actor,
                Reason = request.Reason, CreatedAtUtc = now });
        }
    }

    // ---- Provider no-response: customer Resend -------------------------------------------

    /// <summary>
    /// After the 75-minute no-response notice the customer may resend a next-day request once.
    /// The provider's 90-minute response window restarts from the resend time.
    /// </summary>
    public async Task<BookingResponse> ResendAsync(Guid id, CancellationToken ct)
    {
        var actor = await ActorAsync(false, ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await OwnedAsync(id, actor, false, ct);
        var provider = await providerStore.LockAsync(booking.ProviderId, ct)
            ?? throw new BookingProblem(409, "Provider is unavailable.");
        await db.Entry(booking).ReloadAsync(ct);
        var now = Now;
        if (ExpireIfDue(booking, now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status != BookingStatuses.Pending || booking.BookingType != BookingTypes.Advance)
            throw new BookingProblem(409, "Only a pending next-day booking can be resent.");
        if (booking.NoResponseNoticeSentAtUtc is null)
            throw new BookingProblem(409, "The provider still has time to respond.");
        if (booking.ResendCount >= BookingResponseWindow.MaxResends)
            throw new BookingProblem(409, "This booking request was already resent once.");
        if (booking.PreferredAtUtc <= now.Add(BookingResponseWindow.Advance))
            throw new BookingProblem(409, "The service time is too close to resend this request.");
        await EnsureEligibleAsync(provider, actor, booking.ServiceId, booking.CustomerLatitude,
            booking.CustomerLongitude, new DateTimeOffset(DateTime.SpecifyKind(booking.PreferredAtUtc, DateTimeKind.Utc)), ct);
        booking.RequestSentAtUtc = now;
        booking.ResponseReminderSentAtUtc = null;
        booking.NoResponseNoticeSentAtUtc = null;
        booking.ResendCount++;
        booking.UpdatedAtUtc = now;
        Record(booking, BookingStatuses.Pending, BookingStatuses.Pending, actor, "Customer resent the request.", now);
        Notify(provider.UserId, NotificationType.NearFixBookingRequested, booking.BookingId, ct, Guid.NewGuid());
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    // ---- Cancellation requests after the deadline (Admin decides) ------------------------

    public async Task<CancellationRequestResponse> RequestCancellationAsync(Guid id, bool providerView,
        string? reason, CancellationToken ct)
    {
        var actor = await ActorAsync(providerView, ct);
        var cleanReason = ValidateReason(reason);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await OwnedAsync(id, actor, providerView, ct);
        var provider = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        var now = Now;
        if (booking.Status != BookingStatuses.Accepted)
            throw new BookingProblem(409, "Only an accepted booking needs a cancellation request.");
        var jobStatus = await db.Jobs.Where(x => x.BookingId == id).Select(x => x.Status).SingleOrDefaultAsync(ct);
        if (jobStatus != JobStatuses.Pending)
            throw new BookingProblem(409, "Work has started. Report a problem from the job instead.");
        if (!await NeedsAdminCancellationAsync(booking, now, ct))
            throw new BookingProblem(409, "The booking can still be cancelled directly.");
        if (await db.BookingCancellationRequests.AnyAsync(x => x.BookingId == id
            && x.Status == CancellationRequestStatuses.Pending, ct))
            throw new BookingProblem(409, "A cancellation request is already waiting for Admin review.");
        var row = new BookingCancellationCase
        {
            RequestId = Guid.NewGuid(), BookingId = id, RequestedByUserId = actor,
            RequesterRole = providerView ? CancellationRequestRoles.Provider : CancellationRequestRoles.Customer,
            Reason = cleanReason, Status = CancellationRequestStatuses.Pending,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        db.BookingCancellationRequests.Add(row);
        foreach (var admin in await ActiveAdminsAsync(ct))
            Notify(admin, NotificationType.NearFixCancellationRequested, id, ct, row.RequestId);
        var otherParty = providerView ? booking.CustomerUserId : provider?.UserId;
        if (otherParty is Guid other) Notify(other, NotificationType.NearFixCancellationRequested, id, ct, row.RequestId);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(row);
    }

    public async Task<CancellationRequestResponse[]> CancellationRequestsAsync(Guid id, CancellationToken ct)
    {
        _ = await ParticipantAsync(id, ct);
        var rows = await db.BookingCancellationRequests.AsNoTracking().Where(x => x.BookingId == id)
            .OrderByDescending(x => x.CreatedAtUtc).ToArrayAsync(ct);
        return rows.Select(ToResponse).ToArray();
    }

    public async Task<CancellationRequestPage> AdminCancellationRequestsAsync(string? status, int page,
        int pageSize, CancellationToken ct)
    {
        _ = await AdminAsync(ct);
        ValidatePage(page, pageSize);
        if (status is not null and not (CancellationRequestStatuses.Pending or CancellationRequestStatuses.Approved
            or CancellationRequestStatuses.Rejected)) throw new BookingProblem(400, "Invalid status filter.");
        var query = db.BookingCancellationRequests.AsNoTracking();
        if (status is not null) query = query.Where(x => x.Status == status);
        var total = await query.LongCountAsync(ct);
        var rows = await query.OrderBy(x => x.Status == CancellationRequestStatuses.Pending ? 0 : 1)
            .ThenByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.RequestId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                Row = x, x.Booking.BookingType, BookingStatus = x.Booking.Status, x.Booking.PreferredAtUtc,
                x.Booking.CancellationDeadlineAtUtc, x.Booking.ArrivalVerified, x.Booking.CustomerUserId,
                ProviderName = x.Booking.Provider.DisplayName, ServiceName = x.Booking.Service.Name,
                JobStatus = db.Jobs.Where(j => j.BookingId == x.BookingId).Select(j => j.Status).FirstOrDefault()
            }).ToArrayAsync(ct);
        var customerIds = rows.Select(x => x.CustomerUserId).Distinct().ToArray();
        var customers = await db.UserProfiles.AsNoTracking().Where(x => customerIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.DisplayName, ct);
        var items = rows.Select(x => new AdminCancellationRequestItem(ToResponse(x.Row), x.BookingType,
            x.BookingStatus, x.JobStatus, x.PreferredAtUtc, x.CancellationDeadlineAtUtc, x.ArrivalVerified,
            customers.GetValueOrDefault(x.CustomerUserId), x.ProviderName, x.ServiceName)).ToArray();
        return new(items, page, pageSize, total);
    }

    public async Task<CancellationRequestResponse> DecideCancellationAsync(Guid requestId, bool approve,
        string? note, CancellationToken ct)
    {
        var cleanNote = ValidateReason(note);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await AdminAsync(ct);
        var row = await db.BookingCancellationRequests.SingleOrDefaultAsync(x => x.RequestId == requestId, ct)
            ?? throw new BookingProblem(404, "Cancellation request not found.");
        var booking = await db.Bookings.Include(x => x.Provider).SingleAsync(x => x.BookingId == row.BookingId, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        await db.Entry(row).ReloadAsync(ct);
        if (row.Status != CancellationRequestStatuses.Pending)
            throw new BookingProblem(409, "This cancellation request was already decided.");
        var now = Now;
        if (approve)
        {
            if (booking.Status != BookingStatuses.Accepted)
                throw new BookingProblem(409, "The booking is no longer active.");
            await CancelAcceptedJobAsync(booking, admin, now, ct);
            Transition(booking, BookingStatuses.Cancelled, admin,
                $"Admin approved {row.RequesterRole.ToLowerInvariant()} cancellation request.", now);
            booking.CancelledByUserId = row.RequestedByUserId;
            booking.TransportChargeEligible = false;
        }
        row.Status = approve ? CancellationRequestStatuses.Approved : CancellationRequestStatuses.Rejected;
        row.AdminNote = cleanNote;
        row.DecidedByUserId = admin;
        row.DecidedAtUtc = row.UpdatedAtUtc = now;
        audit?.Stage(new(admin, AuditModule.NearFix, AuditAction.StatusChanged,
            AuditEntityType.BookingCancellationRequest, row.RequestId), ct);
        var type = approve ? NotificationType.NearFixCancellationApproved : NotificationType.NearFixCancellationRejected;
        Notify(booking.CustomerUserId, type, booking.BookingId, ct, row.RequestId);
        Notify(booking.Provider.UserId, type, booking.BookingId, ct, row.RequestId);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(row);
    }

    /// <summary>
    /// Admin cancels a Pending or Accepted booking directly, with a mandatory reason.
    /// Accepted bookings follow the same job rules as an approved cancellation request
    /// (only while work has not started). Open cancellation requests are closed.
    /// </summary>
    public async Task<BookingResponse> AdminCancelAsync(Guid id, string? reason, CancellationToken ct)
    {
        var cleanReason = ValidateReason(reason);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await AdminAsync(ct);
        var booking = await db.Bookings.Include(x => x.Provider).SingleOrDefaultAsync(x => x.BookingId == id, ct)
            ?? throw new BookingProblem(404, "Booking not found.");
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status == BookingStatuses.Cancelled) return ToResponse(booking);
        if (booking.Status is not (BookingStatuses.Pending or BookingStatuses.Accepted))
            throw new BookingProblem(409, "Only pending or accepted bookings can be cancelled.");
        var now = Now;
        if (booking.Status == BookingStatuses.Accepted)
            await CancelAcceptedJobAsync(booking, admin, now, ct);
        const string prefix = "Cancelled by Admin: ";
        Transition(booking, BookingStatuses.Cancelled, admin,
            cleanReason.Length + prefix.Length <= 1000 ? prefix + cleanReason : cleanReason, now);
        booking.CancelledByUserId = admin;
        booking.TransportChargeEligible = false;
        var openRequests = await db.BookingCancellationRequests.Where(x => x.BookingId == id
            && x.Status == CancellationRequestStatuses.Pending).ToArrayAsync(ct);
        foreach (var request in openRequests)
        {
            request.Status = CancellationRequestStatuses.Approved;
            request.AdminNote = cleanReason;
            request.DecidedByUserId = admin;
            request.DecidedAtUtc = request.UpdatedAtUtc = now;
        }
        Notify(booking.CustomerUserId, NotificationType.NearFixBookingCancelled, booking.BookingId, ct);
        Notify(booking.Provider.UserId, NotificationType.NearFixBookingCancelled, booking.BookingId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(booking);
    }

    private async Task<Guid> AdminAsync(CancellationToken ct)
    {
        var id = await IdentityAsync(ct);
        if (!await HasRoleAsync(id, "admin", "shared", ct)) throw new BookingProblem(403, "Admin access required.");
        return id;
    }

    private Task<Guid[]> ActiveAdminsAsync(CancellationToken ct)
        => db.UserRoles.AsNoTracking().Where(x => x.Role.RoleCode == "admin" && x.Role.Scope == "shared"
            && x.User.AccountStatus == "active").Select(x => x.UserId).Distinct().ToArrayAsync(ct);

    private static CancellationRequestResponse ToResponse(BookingCancellationCase x) => new(x.RequestId,
        x.BookingId, x.RequesterRole, x.Reason, x.Status, x.AdminNote, x.CreatedAtUtc, x.DecidedAtUtc);

    public async Task<BookingStatusResponse> StatusAsync(Guid id, CancellationToken ct)
    {
        var booking = await ParticipantAsync(id, ct);
        await ExpireIfDueAsync(booking, ct);
        return new(booking.BookingId, booking.Status, booking.UpdatedAtUtc);
    }

    public async Task<BookingHistoryResponse[]> HistoryAsync(Guid id, int page, int pageSize, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        var booking = await ParticipantAsync(id, ct);
        await ExpireIfDueAsync(booking, ct);
        var rows = await db.BookingStatusHistory.AsNoTracking().Where(x => x.BookingId == id)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.HistoryId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return rows.Select(x => new BookingHistoryResponse(x.HistoryId, x.BookingId,
            x.PreviousStatus, x.NewStatus, x.ActorUserId, x.Reason, x.CreatedAtUtc)).ToArray();
    }

    public async Task<BookingMessageResponse> SendAsync(Guid id, string? content, CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        var text = content?.Trim();
        if (text is not { Length: > 0 and <= 2000 }) throw new BookingProblem(400, "Message content is required (maximum 2000 characters).");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await ParticipantAsync(id, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now))
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new BookingProblem(409, "Booking expired.");
        }
        if (booking.Status is not (BookingStatuses.Pending or BookingStatuses.Accepted))
            throw new BookingProblem(409, "Messages are closed for this booking.");
        var message = new BookingMessage { MessageId = Guid.NewGuid(), BookingId = id,
            SenderUserId = actor, Content = text, CreatedAtUtc = Now };
        db.BookingMessages.Add(message);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToResponse(message);
    }

    public async Task<BookingMessageResponse[]> MessagesAsync(Guid id, int page, int pageSize, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        _ = await ParticipantAsync(id, ct);
        var rows = await db.BookingMessages.AsNoTracking().Where(x => x.BookingId == id)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.MessageId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return rows.Select(ToResponse).ToArray();
    }

    public async Task<BookingMessageResponse> MarkReadAsync(Guid id, Guid messageId, CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await ParticipantAsync(id, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        var message = await db.BookingMessages.SingleOrDefaultAsync(x => x.BookingId == id && x.MessageId == messageId, ct)
            ?? throw new BookingProblem(404, "Message not found.");
        var recipient = message.SenderUserId == booking.CustomerUserId
            ? booking.Provider.UserId : booking.CustomerUserId;
        if (actor != recipient) throw new BookingProblem(404, "Message not found.");
        if (!message.IsRead)
        {
            message.IsRead = true; message.ReadAtUtc = Now;
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return ToResponse(message);
    }

    private async Task EnsureEligibleAsync(Provider provider, Guid customer, Guid serviceId,
        double latitude, double longitude, DateTimeOffset serviceTime, CancellationToken ct)
    {
        // The same registered centre discovery lists the provider by (an older approval without a
        // stored centre is placed at their approved application's district).
        if (!provider.IsActive || provider.VerificationStatus != ProviderVerificationStatus.Verified
            || provider.UserId == customer
            || await ProviderRegisteredCentre.ResolveAsync(db, provider, ct) is not { } centre
            || ProviderService.HaversineDistanceMeters(latitude, longitude, centre.Latitude, centre.Longitude)
                > centre.RadiusKm * 1000d)
            throw new BookingProblem(409, "Provider does not cover this booking.");
        if (!await providerStore.EligibleAccountAsync(provider.UserId, ct)
            || !await db.Users.AnyAsync(x => x.UserId == customer && x.AccountStatus == "active", ct)
            || !await HasRoleAsync(customer, "normal_user", "shared", ct)
            || !await db.ProviderServices.AnyAsync(x => x.ProviderId == provider.ProviderId && x.ServiceId == serviceId
                && x.IsActive && x.Service.IsActive && x.Service.Category.IsActive, ct))
            throw new BookingProblem(409, "Provider or service is not eligible.");
        var state = await jobs.ReadAsync(provider.ProviderId, ct);
        if (!state.IsKnown || state.ActiveJobId == Guid.Empty)
            throw new BookingProblem(503, "Authoritative provider state is unavailable.");
        if (ProviderAvailabilityState.Resolve(provider, state) != "Available" ||
            !await providerStore.IsWithinScheduleAsync(provider.ProviderId, serviceTime, ct))
            throw new BookingProblem(409, "Provider is not available.");
    }

    private async Task<(decimal Amount, Guid Version)> ConfirmLabourPriceAsync(
        BookingWriteRequest request, Guid serviceId, CancellationToken ct)
    {
        var service = db.Database.IsNpgsql()
            ? await db.Services.FromSqlInterpolated($"SELECT * FROM nearfix.services WHERE service_id = {serviceId} FOR SHARE")
                .AsNoTracking().SingleOrDefaultAsync(ct)
            : await db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ServiceId == serviceId, ct);
        if (service?.FixedLabourChargeLkr is not decimal currentAmount
            || service.LabourPriceVersionId is not Guid currentVersion)
            throw new BookingProblem(409, "This service does not have an Admin-configured labour charge yet.");
        if (request.LabourPriceVersionId != currentVersion || request.VisibleLabourChargeLkr != currentAmount)
            throw new BookingProblem(409, "The service labour charge changed. Refresh the service and reconfirm the current price.");
        return (currentAmount, currentVersion);
    }

    private async Task<Guid> IdentityAsync(CancellationToken ct)
    {
        var principal = context.HttpContext?.User;
        var values = principal?.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (values is not { Length: 1 } || !Guid.TryParse(values[0].Value, out var id) || id == Guid.Empty
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct))
            throw new BookingProblem(403, "Booking access denied.");
        return id;
    }

    private async Task<Guid> ActorAsync(bool provider, CancellationToken ct)
    {
        var id = await IdentityAsync(ct);
        if (!await HasRoleAsync(id, provider ? "service_provider" : "normal_user",
            provider ? "nearfix" : "shared", ct)) throw new BookingProblem(403, "Booking access denied.");
        return id;
    }

    private Task<bool> HasRoleAsync(Guid id, string code, string scope, CancellationToken ct)
        => db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == code && x.Role.Scope == scope, ct);

    private async Task<Guid> ProviderIdAsync(Guid userId, CancellationToken ct)
        => await db.Providers.Where(x => x.UserId == userId).Select(x => x.ProviderId).SingleOrDefaultAsync(ct)
            is var id && id != Guid.Empty ? id : throw new BookingProblem(403, "Provider profile required.");

    private async Task<Booking> OwnedAsync(Guid id, Guid actor, bool providerView, CancellationToken ct)
    {
        var providerId = providerView ? await ProviderIdAsync(actor, ct) : Guid.Empty;
        return await db.Bookings.Include(x => x.Provider).SingleOrDefaultAsync(x => x.BookingId == id &&
            (providerView ? x.ProviderId == providerId : x.CustomerUserId == actor), ct)
            ?? throw new BookingProblem(404, "Booking not found.");
    }

    private async Task<Booking> ParticipantAsync(Guid id, CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        var booking = await db.Bookings.Include(x => x.Provider).SingleOrDefaultAsync(x => x.BookingId == id, ct)
            ?? throw new BookingProblem(404, "Booking not found.");
        if (booking.CustomerUserId == actor && await HasRoleAsync(actor, "normal_user", "shared", ct)
            || booking.Provider.UserId == actor && await HasRoleAsync(actor, "service_provider", "nearfix", ct)) return booking;
        throw new BookingProblem(404, "Booking not found.");
    }

    private IQueryable<Booking> Scope(Guid actor, Guid providerId, bool providerView)
        => db.Bookings.Where(x => providerView ? x.ProviderId == providerId : x.CustomerUserId == actor);

    private async Task ExpireOwnedAsync(Guid actor, Guid providerId, bool providerView, CancellationToken ct)
    {
        var cutoff = Now.Subtract(BookingResponseWindow.Shortest);
        var ids = await Scope(actor, providerId, providerView).AsNoTracking()
            .Where(x => x.Status == BookingStatuses.Pending && (x.RequestSentAtUtc ?? x.CreatedAtUtc) <= cutoff)
            .Select(x => x.BookingId).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            var booking = await db.Bookings.SingleOrDefaultAsync(x => x.BookingId == id, ct);
            if (booking is not null) await ExpireIfDueAsync(booking, ct);
        }
    }

    private async Task ExpireIfDueAsync(Booking booking, CancellationToken ct)
    {
        if (!BookingResponseWindow.IsDue(booking, Now)) return;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now)) await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private bool ExpireIfDue(Booking booking, DateTime now)
    {
        if (!BookingResponseWindow.IsDue(booking, now)) return false;
        Transition(booking, BookingStatuses.Expired, null,
            BookingResponseWindow.ExpiryReason(booking.BookingType), now);
        Notify(booking.CustomerUserId, NotificationType.NearFixBookingExpired, booking.BookingId, default);
        var providerUser = booking.Provider?.UserId
            ?? db.Providers.Local.FirstOrDefault(x => x.ProviderId == booking.ProviderId)?.UserId;
        if (providerUser is Guid recipient)
            Notify(recipient, NotificationType.NearFixBookingExpired, booking.BookingId, default);
        return true;
    }

    private void Transition(Booking booking, string next, Guid? actor, string? reason, DateTime now)
    {
        var previous = booking.Status;
        booking.Status = next; booking.Reason = reason; booking.UpdatedAtUtc = now;
        if (next == BookingStatuses.Accepted) booking.AcceptedAtUtc = now;
        if (next == BookingStatuses.Rejected) booking.RejectedAtUtc = now;
        if (next == BookingStatuses.Cancelled) booking.CancelledAtUtc = now;
        if (next == BookingStatuses.Expired) booking.ExpiredAtUtc = now;
        Record(booking, previous, next, actor, reason, now);
    }

    private void Record(Booking booking, string? previous, string next, Guid? actor, string? reason, DateTime now)
        => db.BookingStatusHistory.Add(new BookingStatusHistory { HistoryId = Guid.NewGuid(), BookingId = booking.BookingId,
            PreviousStatus = previous, NewStatus = next, ActorUserId = actor, Reason = reason, CreatedAtUtc = now });

    private void Notify(Guid recipient, NotificationType type, Guid reference, CancellationToken ct,
        Guid? eventId = null)
        => notifications?.Stage(new NotificationWriteRequest(recipient, type, reference, eventId), ct);

    private void ValidateWrite(BookingWriteRequest request)
    {
        if (request.ProviderId is null || request.ProviderId == Guid.Empty
            || request.ServiceId is null || request.ServiceId == Guid.Empty
            || request.WorkDescription?.Trim() is not { Length: > 0 and <= 2000 }
            || request.CustomerLatitude is not double lat || !double.IsFinite(lat) || lat is < -90 or > 90
            || request.CustomerLongitude is not double lon || !double.IsFinite(lon) || lon is < -180 or > 180
            || (request.BookingType == BookingTypes.Instant
                ? request.PreferredAtUtc is not null
                : request.PreferredAtUtc is not DateTime preferred || preferred.Kind != DateTimeKind.Utc || preferred <= Now)
            || request.BookingType is not null and not (BookingTypes.Advance or BookingTypes.SameDay or BookingTypes.Instant))
            throw new BookingProblem(400, "Invalid booking request.");
        if (request.PreferredAtUtc is DateTime scheduled && scheduled > Now.Add(MaxScheduleAhead))
            throw new BookingProblem(400, "Bookings can be scheduled only within the next 48 hours.");
    }

    /// <summary>Rolling scheduling window: a service time may be at most 48 hours ahead.</summary>
    public static readonly TimeSpan MaxScheduleAhead = TimeSpan.FromHours(48);

    private static string ClassifyType(BookingWriteRequest request, DateTime now)
    {
        if (request.BookingType == BookingTypes.Instant) return BookingTypes.Instant;
        var localNow = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, "Asia/Colombo").Date;
        var localPreferred = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(request.PreferredAtUtc!.Value, "Asia/Colombo").Date;
        var type = localPreferred > localNow ? BookingTypes.Advance : BookingTypes.SameDay;
        if (request.BookingType is not null && request.BookingType != type)
            throw new BookingProblem(400, "Booking type does not match the Sri Lankan service date.");
        return type;
    }

    private async Task<TransportSetting?> ConsentedRateAsync(Guid? version, CancellationToken ct)
    {
        var rate = await db.TransportSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.SettingId == TransportSettingService.SettingId, ct);
        if (rate is null)
        {
            if (version.HasValue) throw new BookingProblem(409, "Transport rate is not configured.");
            return null;
        }
        if (version != rate.Version)
            throw new BookingProblem(409, "Customer must consent to the current transport rate version.");
        return rate;
    }

    private static string ValidateReason(string? value)
        => value?.Trim() is { Length: >= 3 and <= 1000 } reason ? reason
            : throw new BookingProblem(400, "A meaningful reason is required.");

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || page > 1_000_000 || pageSize is < 1 or > 100)
            throw new BookingProblem(400, "Invalid pagination.");
    }

    private static void ValidateStatusFilter(string? status)
    {
        if (status is not null && status is not (BookingStatuses.Pending or BookingStatuses.Accepted
            or BookingStatuses.Rejected or BookingStatuses.Cancelled or BookingStatuses.Expired
            or BookingStatuses.Terminated))
            throw new BookingProblem(400, "Invalid status filter.");
    }


    // Resolves display names for read/list responses in three set-based queries (no N+1).
    // Callers are participant-scoped (OwnedAsync/Scope), so providerView identifies the viewer's side.
    private async Task<BookingResponse[]> WithNamesAsync(IReadOnlyCollection<BookingResponse> items, CancellationToken ct,
        bool providerView)
    {
        if (items.Count == 0) return [];
        var providerIds = items.Select(x => x.ProviderId).Distinct().ToArray();
        var serviceIds = items.Select(x => x.ServiceId).Distinct().ToArray();
        var customerIds = items.Select(x => x.CustomerUserId).Distinct().ToArray();
        var providers = await db.Providers.AsNoTracking().Where(x => providerIds.Contains(x.ProviderId))
            .ToDictionaryAsync(x => x.ProviderId, x => new { x.DisplayName, x.UserId }, ct);
        var services = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ServiceId))
            .ToDictionaryAsync(x => x.ServiceId, x => x.Name, ct);
        var customers = await db.UserProfiles.AsNoTracking().Where(x => customerIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.DisplayName, ct);

        // Contact numbers are shared only from acceptance until work starts (job still Pending).
        var acceptedIds = items.Where(x => x.Status == BookingStatuses.Accepted).Select(x => x.BookingId).ToArray();
        var contactable = acceptedIds.Length == 0 ? new HashSet<Guid>()
            : (await db.Jobs.AsNoTracking()
                .Where(j => acceptedIds.Contains(j.BookingId) && j.Status == JobStatuses.Pending)
                .Select(j => j.BookingId).ToArrayAsync(ct)).ToHashSet();
        Guid? OtherUser(BookingResponse x) => providerView ? x.CustomerUserId
            : providers.TryGetValue(x.ProviderId, out var p) ? p.UserId : null;
        var contactUserIds = items.Where(x => contactable.Contains(x.BookingId))
            .Select(OtherUser).OfType<Guid>().Distinct().ToArray();
        var phones = contactUserIds.Length == 0 ? new Dictionary<Guid, string?>()
            : await db.UserProfiles.AsNoTracking().Where(x => contactUserIds.Contains(x.UserId))
                .ToDictionaryAsync(x => x.UserId, x => x.MobileNumber, ct);

        return items.Select(x => x with
        {
            ProviderName = providers.GetValueOrDefault(x.ProviderId)?.DisplayName,
            ServiceName = services.GetValueOrDefault(x.ServiceId),
            CustomerName = customers.GetValueOrDefault(x.CustomerUserId),
            ContactPhone = contactable.Contains(x.BookingId) && OtherUser(x) is Guid other
                ? phones.GetValueOrDefault(other) : null
        }).ToArray();
    }
    private static BookingResponse ToResponse(Booking x) => new BookingResponse(x.BookingId, x.CustomerUserId, x.ProviderId,
        x.ServiceId, x.WorkDescription, x.CustomerLatitude, x.CustomerLongitude, x.PreferredAtUtc,
        x.Status, x.Reason, x.CreatedAtUtc, x.UpdatedAtUtc, x.AcceptedAtUtc, x.RejectedAtUtc,
        x.CancelledAtUtc, x.ExpiredAtUtc, x.BookingType, x.CancellationDeadlineAtUtc,
        x.CancellationReminderAtUtc, x.CancelledByUserId, x.ArrivalVerified,
        x.TransportChargeEligible, x.AgreedTransportRateLkrPerKm, x.TransportRateConsentVersion, x.AgreedDistanceKm,
        x.AgreedTransportChargeLkr, x.TerminatedAtUtc) with
        {
            AgreedLabourChargeLkr = x.AgreedLabourChargeLkr, LabourPriceVersionId = x.LabourPriceVersionId,
            ResponseDeadlineAtUtc = x.Status == BookingStatuses.Pending ? BookingResponseWindow.ExpiresAt(x) : null,
            NoResponseNoticeSentAtUtc = x.NoResponseNoticeSentAtUtc, ResendCount = x.ResendCount,
            CanResend = x.Status == BookingStatuses.Pending && x.BookingType == BookingTypes.Advance
                && x.NoResponseNoticeSentAtUtc is not null && x.ResendCount < BookingResponseWindow.MaxResends
        };

    private static BookingMessageResponse ToResponse(BookingMessage x) => new(x.MessageId, x.BookingId,
        x.SenderUserId, x.Content, x.IsRead, x.ReadAtUtc, x.CreatedAtUtc);
}
