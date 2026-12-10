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
    NotificationService? notifications = null)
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
        return (await WithNamesAsync([ToResponse(booking)], ct))[0];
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
        return new(await WithNamesAsync(rows.Select(ToResponse).ToArray(), ct), page, pageSize);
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
            BookingTypes.Advance => (TimeSpan.FromHours(2), TimeSpan.FromMinutes(15)),
            BookingTypes.SameDay => (TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(5)),
            _ => (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1))
        };
        var deadline = now.Add(window);
        if (booking.BookingType != BookingTypes.Instant && deadline > booking.PreferredAtUtc)
            deadline = booking.PreferredAtUtc;
        booking.CancellationDeadlineAtUtc = deadline;
        booking.CancellationReminderAtUtc = deadline.Subtract(reminder);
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
        var mandatoryReason = assignedProvider || booking.ArrivalVerified
            || booking.Status == BookingStatuses.Accepted && booking.CancellationDeadlineAtUtc is null
            || booking.CancellationDeadlineAtUtc <= now;
        var cleanReason = mandatoryReason || reason is not null ? ValidateReason(reason) : null;
        if (booking.Status == BookingStatuses.Accepted)
        {
            var job = await db.Jobs.SingleOrDefaultAsync(x => x.BookingId == id, ct)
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
        if (!provider.IsActive || provider.VerificationStatus != ProviderVerificationStatus.Verified
            || provider.UserId == customer || provider.ServiceRadiusKm is not int radius
            || provider.Latitude is not double centreLat || provider.Longitude is not double centreLon
            || !double.IsFinite(centreLat) || !double.IsFinite(centreLon)
            || ProviderService.HaversineDistanceMeters(latitude, longitude, centreLat, centreLon) > radius * 1000d)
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
        var cutoff = Now.AddHours(-24);
        var ids = await Scope(actor, providerId, providerView).AsNoTracking()
            .Where(x => x.Status == BookingStatuses.Pending && x.CreatedAtUtc <= cutoff)
            .Select(x => x.BookingId).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            var booking = await db.Bookings.SingleOrDefaultAsync(x => x.BookingId == id, ct);
            if (booking is not null) await ExpireIfDueAsync(booking, ct);
        }
    }

    private async Task ExpireIfDueAsync(Booking booking, CancellationToken ct)
    {
        if (booking.Status != BookingStatuses.Pending || booking.CreatedAtUtc > Now.AddHours(-24)) return;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        _ = await providerStore.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        if (ExpireIfDue(booking, Now)) await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private bool ExpireIfDue(Booking booking, DateTime now)
    {
        if (booking.Status != BookingStatuses.Pending || booking.CreatedAtUtc > now.AddHours(-24)) return false;
        Transition(booking, BookingStatuses.Expired, null, "Pending request expired after 24 hours.", now);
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

    private void Notify(Guid recipient, NotificationType type, Guid reference, CancellationToken ct)
        => notifications?.Stage(new NotificationWriteRequest(recipient, type, reference), ct);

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
    }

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
    private async Task<BookingResponse[]> WithNamesAsync(IReadOnlyCollection<BookingResponse> items, CancellationToken ct)
    {
        if (items.Count == 0) return [];
        var providerIds = items.Select(x => x.ProviderId).Distinct().ToArray();
        var serviceIds = items.Select(x => x.ServiceId).Distinct().ToArray();
        var customerIds = items.Select(x => x.CustomerUserId).Distinct().ToArray();
        var providers = await db.Providers.AsNoTracking().Where(x => providerIds.Contains(x.ProviderId))
            .ToDictionaryAsync(x => x.ProviderId, x => x.DisplayName, ct);
        var services = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ServiceId))
            .ToDictionaryAsync(x => x.ServiceId, x => x.Name, ct);
        var customers = await db.UserProfiles.AsNoTracking().Where(x => customerIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.DisplayName, ct);
        return items.Select(x => x with
        {
            ProviderName = providers.GetValueOrDefault(x.ProviderId),
            ServiceName = services.GetValueOrDefault(x.ServiceId),
            CustomerName = customers.GetValueOrDefault(x.CustomerUserId)
        }).ToArray();
    }
    private static BookingResponse ToResponse(Booking x) => new BookingResponse(x.BookingId, x.CustomerUserId, x.ProviderId,
        x.ServiceId, x.WorkDescription, x.CustomerLatitude, x.CustomerLongitude, x.PreferredAtUtc,
        x.Status, x.Reason, x.CreatedAtUtc, x.UpdatedAtUtc, x.AcceptedAtUtc, x.RejectedAtUtc,
        x.CancelledAtUtc, x.ExpiredAtUtc, x.BookingType, x.CancellationDeadlineAtUtc,
        x.CancellationReminderAtUtc, x.CancelledByUserId, x.ArrivalVerified,
        x.TransportChargeEligible, x.AgreedTransportRateLkrPerKm, x.TransportRateConsentVersion, x.AgreedDistanceKm,
        x.AgreedTransportChargeLkr, x.TerminatedAtUtc) with
        { AgreedLabourChargeLkr = x.AgreedLabourChargeLkr, LabourPriceVersionId = x.LabourPriceVersionId };

    private static BookingMessageResponse ToResponse(BookingMessage x) => new(x.MessageId, x.BookingId,
        x.SenderUserId, x.Content, x.IsRead, x.ReadAtUtc, x.CreatedAtUtc);
}
