using Aran.Api.DTOs;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task ArrivalFollowUpIsGeneratedOnceAtOneHour()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var report = new ArrivalReport
        {
            ReportId = Guid.NewGuid(),
            JobId = job.JobId,
            Latitude = 6.9271,
            Longitude = 79.8612,
            ReportedAtUtc = now.UtcDateTime.AddMinutes(-61),
            Status = ArrivalStatuses.Pending
        };
        _db.ArrivalReports.Add(report);
        await _db.SaveChangesAsync();
        var clock = new FixedClock(now);
        var processor = new NearFixLifecycleProcessor(
            _db,
            new ProviderAvailabilityStore(_db),
            new NotificationService(_db, clock, _http),
            clock,
            Options.Create(new NearFixLifecycleOptions { Enabled = true }));

        await processor.ProcessBatchAsync(default);
        await processor.ProcessBatchAsync(default);

        Assert.Single(await _db.Notifications.AsNoTracking().Where(x =>
            x.UserId == _providerUser &&
            x.NotificationType == NotificationType.NearFixStartReminder &&
            x.ReferenceId == job.JobId &&
            x.EventId == report.ReportId).ToArrayAsync());
    }

    [Theory]
    [InlineData(BookingTypes.Advance, 2880, 120, 105)]
    [InlineData(BookingTypes.SameDay, 20, 20, 10)]
    [InlineData(BookingTypes.Instant, 0, 5, null)]
    public async Task AcceptanceStoresSriLankaBookingTypeAndCappedDeadline(
        string type, int preferredMinutes, int deadlineMinutes, int? reminderMinutes)
    {
        var now = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        var clock = new FixedClock(now);
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, clock, new JobLifecycle(_db));
        Actor(_customer);
        var booking = await bookings.CreateAsync(new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Repair sink",
            CustomerLatitude = 0, CustomerLongitude = 0,
            BookingType = type,
            PreferredAtUtc = type == BookingTypes.Instant ? null : now.UtcDateTime.AddMinutes(preferredMinutes),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion
        }, default);
        Actor(_providerUser);
        var accepted = await bookings.AcceptAsync(booking.BookingId, default);
        Assert.Equal(type, accepted.BookingType);
        Assert.Equal(now.UtcDateTime.AddMinutes(deadlineMinutes), accepted.CancellationDeadlineAtUtc);
        Assert.Equal(reminderMinutes is int lead ? now.UtcDateTime.AddMinutes(lead) : null,
            accepted.CancellationReminderAtUtc);
    }

    [Fact]
    public async Task BookingMoreThanFortyEightHoursAheadIsRejected()
    {
        var now = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now), new JobLifecycle(_db));
        Actor(_customer);
        var problem = await Assert.ThrowsAsync<BookingProblem>(() => bookings.CreateAsync(new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Repair sink",
            CustomerLatitude = 0, CustomerLongitude = 0,
            PreferredAtUtc = now.UtcDateTime.AddHours(48).AddMinutes(1),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion
        }, default));
        Assert.Equal(400, problem.Status);
    }

    [Fact]
    public async Task UnansweredNextDayRequestRemindsNotifiesAndClosesAtNinetyMinutes()
    {
        var now = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now), new JobLifecycle(_db));
        Actor(_customer);
        var booking = await bookings.CreateAsync(new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Repair sink",
            CustomerLatitude = 0, CustomerLongitude = 0, BookingType = BookingTypes.Advance,
            PreferredAtUtc = now.UtcDateTime.AddHours(30),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion
        }, default);
        async Task Process(int minutes)
        {
            var clock = new FixedClock(now.AddMinutes(minutes));
            await new NearFixLifecycleProcessor(_db, new ProviderAvailabilityStore(_db),
                new NotificationService(_db, clock, _http), clock,
                Options.Create(new NearFixLifecycleOptions())).ProcessBatchAsync(default);
        }
        int Count(NotificationType type) => _db.Notifications.Count(x => x.NotificationType == type
            && x.ReferenceId == booking.BookingId);
        await Process(59);
        Assert.Equal(0, Count(NotificationType.NearFixBookingResponseReminder));
        await Process(60);
        await Process(61);
        Assert.Equal(1, Count(NotificationType.NearFixBookingResponseReminder));
        Assert.Equal(0, Count(NotificationType.NearFixBookingNoResponse));
        await Process(75);
        await Process(76);
        Assert.Equal(1, Count(NotificationType.NearFixBookingNoResponse));
        _db.ChangeTracker.Clear();
        Assert.Equal(BookingStatuses.Pending, (await _db.Bookings.SingleAsync()).Status);

        // Customer resends once: the 90-minute window restarts from the resend.
        var resendAt = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now.AddMinutes(80)), new JobLifecycle(_db));
        var resent = await resendAt.ResendAsync(booking.BookingId, default);
        Assert.Equal(1, resent.ResendCount);
        Assert.False(resent.CanResend);
        await Process(80 + 89);
        _db.ChangeTracker.Clear();
        Assert.Equal(BookingStatuses.Pending, (await _db.Bookings.SingleAsync()).Status);
        await Process(80 + 90);
        _db.ChangeTracker.Clear();
        Assert.Equal(BookingStatuses.Expired, (await _db.Bookings.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(BookingTypes.Instant, 5)]
    [InlineData(BookingTypes.SameDay, 15)]
    public async Task UnansweredInstantAndSameDayRequestsClose(string type, int minutes)
    {
        var now = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now), new JobLifecycle(_db));
        Actor(_customer);
        var booking = await bookings.CreateAsync(new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Repair sink",
            CustomerLatitude = 0, CustomerLongitude = 0, BookingType = type,
            PreferredAtUtc = type == BookingTypes.Instant ? null : now.UtcDateTime.AddMinutes(120),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion
        }, default);
        var before = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now.AddMinutes(minutes).AddSeconds(-1)), new JobLifecycle(_db));
        Assert.Equal(BookingStatuses.Pending, (await before.ReadAsync(booking.BookingId, false, default)).Status);
        var after = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now.AddMinutes(minutes)), new JobLifecycle(_db));
        Assert.Equal(BookingStatuses.Expired, (await after.ReadAsync(booking.BookingId, false, default)).Status);
    }

    [Fact]
    public async Task RejectedAndStaleStartRequestsCannotStartWork()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var service = JobService();
        var first = await service.StartAsync(job.JobId, default);
        Actor(_customer);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.DecideStartAsync(
            job.JobId, first.ActiveStartRequestId!.Value, false, null, default))).Status);
        Assert.Equal(JobStatuses.Pending, (await service.DecideStartAsync(job.JobId,
            first.ActiveStartRequestId!.Value, false, "Provider is not ready", default)).Status);
        Actor(_providerUser);
        var second = await service.StartAsync(job.JobId, default);
        Assert.NotEqual(first.ActiveStartRequestId, second.ActiveStartRequestId);
        Actor(_customer);
        Assert.Equal(second.ActiveStartRequestId,
            Assert.Single((await service.ListAsync(1, 20, null, default)).Items).ActiveStartRequestId);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.DecideStartAsync(
            job.JobId, first.ActiveStartRequestId!.Value, true, null, default))).Status);
        Assert.Equal(JobStatuses.Pending, (await service.ReadAsync(job.JobId, default)).Status);
        Assert.Equal(JobStatuses.InProgress, (await service.DecideStartAsync(job.JobId,
            second.ActiveStartRequestId!.Value, true, null, default)).Status);
    }

    [Fact]
    public async Task CancellationInvalidatesStartRequestAndNeverChargesUnverifiedArrival()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        // A Start Work request needs a confirmed arrival, so cancellation goes through Admin review.
        Actor(_customer);
        var request = await _bookings.RequestCancellationAsync(job.BookingId, false, "Plans changed", default);
        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Roles.Add(new Aran.Api.Infrastructure.Persistence.Entities.Role
            { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.Users.Add(new Aran.Api.Infrastructure.Persistence.Entities.User { UserId = admin,
            LoginIdentifier = $"{admin}@example.test", NormalizedLoginIdentifier = $"{admin}@example.test",
            AccountStatus = "active" });
        _db.UserRoles.Add(new Aran.Api.Infrastructure.Persistence.Entities.UserRole
            { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        Actor(admin);
        await _bookings.DecideCancellationAsync(request.RequestId, true, "Customer reason accepted", default);
        Actor(_customer);
        Assert.False((await _db.Bookings.SingleAsync()).TransportChargeEligible);
        Assert.Equal(JobStatuses.Cancelled, (await _db.Jobs.SingleAsync()).Status);
        Assert.Equal(StartWorkRequestStatuses.Cancelled, (await _db.StartWorkRequests.SingleAsync()).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => JobService().DecideStartAsync(
            job.JobId, start.ActiveStartRequestId!.Value, true, null, default))).Status);
        Assert.Equal(1, await _db.BookingStatusHistory.CountAsync(x => x.BookingId == job.BookingId
            && x.NewStatus == BookingStatuses.Cancelled));
        await _bookings.CancelAsync(job.BookingId, null, default);
        Assert.Equal(1, await _db.BookingStatusHistory.CountAsync(x => x.BookingId == job.BookingId
            && x.NewStatus == BookingStatuses.Cancelled));
    }

    [Fact]
    public async Task AdminCancelsAcceptedBookingDirectlyWithReasonAndClosesOpenRequests()
    {
        var job = await AcceptedJobAsync();
        var deadline = (await _db.Bookings.SingleAsync()).CancellationDeadlineAtUtc!.Value;
        var later = new FixedClock(new DateTimeOffset(deadline.AddMinutes(1), TimeSpan.Zero));
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, later, new JobLifecycle(_db),
            new NotificationService(_db, later, _http), new AuditLogService(_db, later));
        Actor(_customer);
        Assert.Equal(403, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.AdminCancelAsync(job.BookingId, "Not an admin", default))).Status);
        var request = await bookings.RequestCancellationAsync(job.BookingId, false, "Plans changed", default);

        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Roles.Add(new Aran.Api.Infrastructure.Persistence.Entities.Role
            { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.Users.Add(new Aran.Api.Infrastructure.Persistence.Entities.User { UserId = admin,
            LoginIdentifier = $"{admin}@example.test", NormalizedLoginIdentifier = $"{admin}@example.test",
            AccountStatus = "active" });
        _db.UserRoles.Add(new Aran.Api.Infrastructure.Persistence.Entities.UserRole
            { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        Actor(admin);

        Assert.Equal(400, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.AdminCancelAsync(job.BookingId, " ", default))).Status);
        var result = await bookings.AdminCancelAsync(job.BookingId, "Duplicate booking", default);

        Assert.Equal(BookingStatuses.Cancelled, result.Status);
        var booking = await _db.Bookings.SingleAsync();
        Assert.Equal(admin, booking.CancelledByUserId);
        Assert.False(booking.TransportChargeEligible);
        Assert.Equal(JobStatuses.Cancelled, (await _db.Jobs.SingleAsync()).Status);
        Assert.Contains(await _db.BookingStatusHistory.Where(x => x.BookingId == job.BookingId
            && x.NewStatus == BookingStatuses.Cancelled).Select(x => x.Reason).ToArrayAsync(),
            reason => reason == "Cancelled by Admin: Duplicate booking");
        var closed = await _db.BookingCancellationRequests.SingleAsync(x => x.RequestId == request.RequestId);
        Assert.Equal(CancellationRequestStatuses.Approved, closed.Status);

        // Repeating is harmless.
        Assert.Equal(BookingStatuses.Cancelled,
            (await bookings.AdminCancelAsync(job.BookingId, "Duplicate booking", default)).Status);
    }

    [Fact]
    public async Task CancellationAfterDeadlineNeedsAdminApprovalAndDoesNotChargeWithoutArrival()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        var deadline = (await _db.Bookings.SingleAsync()).CancellationDeadlineAtUtc!.Value;
        var later = new FixedClock(new DateTimeOffset(deadline.AddMinutes(1), TimeSpan.Zero));
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, later, new JobLifecycle(_db),
            new NotificationService(_db, later, _http), new AuditLogService(_db, later));
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.CancelAsync(job.BookingId, "Plans changed", default))).Status);

        // The request alone does not cancel; the booking and job stay active.
        var request = await bookings.RequestCancellationAsync(job.BookingId, false, "Plans changed", default);
        Assert.Equal(CancellationRequestStatuses.Pending, request.Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.RequestCancellationAsync(job.BookingId, false, "Plans changed again", default))).Status);
        Assert.Equal(BookingStatuses.Accepted, (await _db.Bookings.SingleAsync()).Status);
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.SingleAsync()).Status);

        // Only an Admin can decide it.
        Assert.Equal(403, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.DecideCancellationAsync(request.RequestId, true, "Approved", default))).Status);
        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Roles.Add(new Aran.Api.Infrastructure.Persistence.Entities.Role
            { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.Users.Add(new Aran.Api.Infrastructure.Persistence.Entities.User { UserId = admin,
            LoginIdentifier = $"{admin}@example.test", NormalizedLoginIdentifier = $"{admin}@example.test",
            AccountStatus = "active" });
        _db.UserRoles.Add(new Aran.Api.Infrastructure.Persistence.Entities.UserRole
            { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        Actor(admin);
        Assert.Single((await bookings.AdminCancellationRequestsAsync(
            CancellationRequestStatuses.Pending, 1, 20, default)).Items);
        var approved = await bookings.DecideCancellationAsync(request.RequestId, true, "Customer reason accepted", default);
        Assert.Equal(CancellationRequestStatuses.Approved, approved.Status);
        var booking = await _db.Bookings.SingleAsync();
        Assert.Equal(BookingStatuses.Cancelled, booking.Status);
        Assert.False(booking.TransportChargeEligible);
        Assert.Equal(JobStatuses.Cancelled, (await _db.Jobs.SingleAsync()).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            bookings.DecideCancellationAsync(request.RequestId, false, "Too late", default))).Status);
    }

    [Fact]
    public async Task ScheduledBookingCannotBeAcceptedAfterServiceTime()
    {
        var now = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        var bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now), new JobLifecycle(_db));
        Actor(_customer);
        var booking = await bookings.CreateAsync(new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Repair sink",
            CustomerLatitude = 0, CustomerLongitude = 0,
            BookingType = BookingTypes.SameDay, PreferredAtUtc = now.UtcDateTime.AddMinutes(20),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion
        }, default);
        var after = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, new FixedClock(now.AddMinutes(21)), new JobLifecycle(_db));
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            after.AcceptAsync(booking.BookingId, default))).Status);
        Assert.Empty(await _db.Jobs.ToArrayAsync());
    }

    [Fact]
    public async Task StartedWorkCannotBeCancelled()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var request = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, request.ActiveStartRequestId!.Value,
            true, null, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.CancelAsync(job.BookingId, "Changed plans", default))).Status);
        Assert.Equal(JobStatuses.InProgress, (await _db.Jobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task RateChangeRequiresRenewedConsentAndIsAudited()
    {
        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Roles.Add(new Aran.Api.Infrastructure.Persistence.Entities.Role
            { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.Users.Add(new Aran.Api.Infrastructure.Persistence.Entities.User { UserId = admin,
            LoginIdentifier = $"{admin}@example.test", NormalizedLoginIdentifier = $"{admin}@example.test",
            AccountStatus = "active" });
        _db.UserRoles.Add(new Aran.Api.Infrastructure.Persistence.Entities.UserRole
            { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        var settings = new TransportSettingService(_db, new AuditLogService(_db, TimeProvider.System),
            _http, TimeProvider.System);
        Actor(admin);
        var first = await settings.UpdateAsync(new(120.00m), default);
        Actor(_customer);
        Assert.Equal(403, (await Assert.ThrowsAsync<BookingProblem>(() =>
            settings.UpdateAsync(new(130.00m), default))).Status);
        Actor(admin);
        Assert.Equal(400, (await Assert.ThrowsAsync<BookingProblem>(() =>
            settings.UpdateAsync(new(-1.00m), default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<BookingProblem>(() =>
            settings.UpdateAsync(new(null), default))).Status);
        Actor(_customer);
        var input = new BookingWriteRequest { ProviderId = _provider, ServiceId = _service,
            WorkDescription = "Repair sink", CustomerLatitude = 0, CustomerLongitude = 0,
            PreferredAtUtc = DateTime.UtcNow.AddHours(30), TransportRateConsentVersion = first.Version,
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion };
        var booking = await _bookings.CreateAsync(input, default);
        Actor(admin);
        var second = await settings.UpdateAsync(new(150.00m), default);
        Assert.NotEqual(first.Version, second.Version);
        Assert.Equal(2, await _db.AuditLogs.CountAsync(x => x.EntityType == AuditEntityType.TransportSetting));
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.AcceptAsync(booking.BookingId, default))).Status);
        Assert.Equal(120.00m, (await _db.Bookings.SingleAsync()).AgreedTransportRateLkrPerKm);
    }

    [Fact]
    public async Task ReminderAndExpiryProcessingAreIdempotentAndNeverStartWork()
    {
        var job = await AcceptedJobAsync();
        var now = DateTimeOffset.UtcNow;
        var booking = await _db.Bookings.SingleAsync(x => x.BookingId == job.BookingId);
        booking.CancellationReminderAtUtc = now.UtcDateTime.AddSeconds(-1);
        booking.CancellationDeadlineAtUtc = now.UtcDateTime.AddMinutes(4);
        await _db.SaveChangesAsync();
        Actor(_providerUser);
        var startService = new JobService(_db, new ProviderAvailabilityStore(_db),
            new JobLifecycle(_db), _http, new FixedClock(now),
            Options.Create(new StartWorkOptions { ReminderAfterMinutes = 1, ExpiryAfterMinutes = 2 }));
        var start = await startService.StartAsync(job.JobId, default);
        var later = new FixedClock(now.AddMinutes(3));
        var processor = new NearFixLifecycleProcessor(_db, new ProviderAvailabilityStore(_db),
            new NotificationService(_db, later, _http), later,
            Options.Create(new NearFixLifecycleOptions()));
        await processor.ProcessBatchAsync(default);
        await processor.ProcessBatchAsync(default);
        Assert.Equal(1, await _db.Notifications.CountAsync(x => x.UserId == _customer
            && x.NotificationType == NotificationType.NearFixCancellationDeadlineReminder));
        Assert.Equal(1, await _db.Notifications.CountAsync(x => x.UserId == _customer
            && x.NotificationType == NotificationType.NearFixStartExpired));
        Assert.Equal(StartWorkRequestStatuses.Expired,
            (await _db.StartWorkRequests.SingleAsync(x => x.RequestId == start.ActiveStartRequestId)).Status);
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.SingleAsync()).Status);
    }
}
