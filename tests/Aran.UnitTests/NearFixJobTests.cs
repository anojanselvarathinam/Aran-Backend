using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Quotations;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

// Reuses the booking fixture so integration exercises the same persisted participants,
// service eligibility and authoritative availability contracts as acceptance.
public sealed partial class NearFixBookingTests
{
    private JobService JobService() => new(_db, new ProviderAvailabilityStore(_db),
        new JobLifecycle(_db), _http, TimeProvider.System);

    private async Task<Job> AcceptedJobAsync(bool confirmedArrival = true)
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        Actor(_providerUser);
        await _bookings.AcceptAsync(booking.BookingId, default);
        var job = await _db.Jobs.Include(x => x.Booking).SingleAsync(x => x.BookingId == booking.BookingId);
        var now = DateTime.UtcNow;
        _db.Quotations.Add(new Quotation
        {
            QuotationId = Guid.NewGuid(),
            BookingId = booking.BookingId,
            JobId = job.JobId,
            ProviderId = job.ProviderId,
            CustomerUserId = booking.CustomerUserId,
            Status = QuotationStatuses.Approved,
            LabourTotalLkr = 5000m,
            MaterialsTotalLkr = 0m,
            InspectionTotalLkr = 0m,
            TravelTotalLkr = 0m,
            CustomerTotalLkr = 5000m,
            SubmittedByUserId = _providerUser,
            SubmittedAtUtc = now,
            UpdatedAtUtc = now,
            DecidedByUserId = _customer,
            DecidedAtUtc = now
        });
        if (confirmedArrival)
        {
            // Work may only start after the customer confirmed the provider's arrival.
            _db.ArrivalReports.Add(new ArrivalReport { ReportId = Guid.NewGuid(), JobId = job.JobId,
                Latitude = 6.9271, Longitude = 79.8612, ReportedAtUtc = now,
                Status = ArrivalStatuses.Confirmed, DecidedByUserId = _customer, DecidedAtUtc = now });
            job.Booking.ArrivalVerified = true;
        }
        await _db.SaveChangesAsync();
        return job;
    }

    [Fact]
    public async Task AcceptanceCreatesExactlyOnePendingJobAndInitialHistory()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        Assert.Equal(JobStatuses.Pending, job.Status);
        Assert.Equal(_provider, job.ProviderId);
        var entry = await _db.JobStatusHistory.SingleAsync(x => x.JobId == job.JobId);
        Assert.Null(entry.PreviousStatus);
        Assert.Equal(_providerUser, entry.ActorUserId);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.AcceptAsync(job.BookingId, default))).Status);
        Assert.Single(await _db.Jobs.ToArrayAsync());
        Assert.Single(await _db.JobStatusHistory.ToArrayAsync());
    }

    [Fact]
    public async Task FullJobLifecycleRetainsBusyUntilConfirmationAndAllowsNextBooking()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var service = JobService();
        var provider = await _db.Providers.SingleAsync();
        async Task<string> Availability() => ProviderAvailabilityState.Resolve(provider,
            await new BookingJobState(_db).ReadAsync(_provider));
        Assert.Equal("Busy", await Availability());
        var start = await service.StartAsync(job.JobId, default);
        Assert.Equal(JobStatuses.Pending, start.Status);
        Assert.NotNull(start.ActiveStartRequestId);
        Actor(_customer);
        Assert.Equal(JobStatuses.InProgress, (await service.DecideStartAsync(job.JobId,
            start.ActiveStartRequestId!.Value, true, null, default)).Status);
        Actor(_providerUser);
        Assert.Equal("Busy", await Availability());
        Assert.Equal(JobStatuses.AwaitingConfirmation, (await service.CompleteAsync(job.JobId, default)).Status);
        Assert.Equal("Busy", await Availability());
        Actor(_customer);
        var confirmed = await service.ConfirmAsync(job.JobId, default);
        Assert.Equal(JobStatuses.Completed, confirmed.Status);
        Assert.True(confirmed.StartedAtUtc <= confirmed.WorkCompletedAtUtc);
        Assert.True(confirmed.WorkCompletedAtUtc <= confirmed.ConfirmedAtUtc);
        Assert.Equal("Available", await Availability());
        Assert.Equal(BookingStatuses.Accepted, job.Booking.Status);
        Assert.Equal(4, (await service.HistoryAsync(job.JobId, 1, 20, default)).Length);
        var next = await _bookings.CreateAsync(Request(), default);
        Actor(_providerUser);
        await _bookings.AcceptAsync(next.BookingId, default);
        Assert.Equal(2, await _db.Jobs.CountAsync());
        Assert.Equal("Busy", await Availability());
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("deactivated")]
    [InlineData("unverified")]
    public async Task ConfirmationDoesNotOverrideProviderRestrictions(string restriction)
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        var provider = await _db.Providers.SingleAsync();
        if (restriction == "offline") provider.IsAvailable = false;
        if (restriction == "deactivated") provider.IsActive = false;
        if (restriction == "unverified") provider.VerificationStatus = ProviderVerificationStatus.Pending;
        await _db.SaveChangesAsync();
        Actor(_customer);
        await JobService().ConfirmAsync(job.JobId, default);
        Assert.Equal("Offline", ProviderAvailabilityState.Resolve(provider,
            await new BookingJobState(_db).ReadAsync(_provider)));
    }

    [Fact]
    public async Task InvalidAndRepeatedTransitionsDoNotAppendHistory()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var service = JobService();
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.CompleteAsync(job.JobId, default))).Status);
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmAsync(job.JobId, default))).Status);
        Actor(_providerUser);
        var start = await service.StartAsync(job.JobId, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.StartAsync(job.JobId, default))).Status);
        Actor(_customer);
        await service.DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await service.CompleteAsync(job.JobId, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.CompleteAsync(job.JobId, default))).Status);
        Actor(_customer);
        await service.ConfirmAsync(job.JobId, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmAsync(job.JobId, default))).Status);
        Assert.Equal(4, await _db.JobStatusHistory.CountAsync());
    }

    [Fact]
    public async Task JobOwnershipPersistedRolesAndAccountStatusAreRequired()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var service = JobService();
        Actor(_otherCustomer);
        Assert.Empty((await service.ListAsync(1, 20, null, default)).Items);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.ReadAsync(job.JobId, default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.HistoryAsync(job.JobId, 1, 20, default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.StartAsync(job.JobId, default))).Status);
        Actor(_customer);
        Assert.Single((await service.ListAsync(1, 20, JobStatuses.Pending, default)).Items);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.StartAsync(job.JobId, default))).Status);
        Actor(_providerUser);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmAsync(job.JobId, default))).Status);
        _db.UserRoles.Remove(await _db.UserRoles.SingleAsync(x => x.UserId == _providerUser));
        await _db.SaveChangesAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.ReadAsync(job.JobId, default))).Status);
        Actor(_customer);
        (await _db.Users.SingleAsync(x => x.UserId == _customer)).AccountStatus = "inactive";
        await _db.SaveChangesAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmAsync(job.JobId, default))).Status);
    }

    [Fact]
    public async Task JobPaginationAndStatusAreValidated()
    {
        _ = await AcceptedJobAsync();
        Actor(_providerUser);
        var service = JobService();
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.ListAsync(0, 20, null, default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.ListAsync(1, 101, null, default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.ListAsync(1, 20, "invalid", default))).Status);
    }

    [Theory]
    [InlineData("jobs")]
    [InlineData("job_status_history")]
    public async Task JobInsertFailureRollsBackAcceptanceAndOtherBookingRejections(string table)
    {
        Actor(_customer);
        var first = await _bookings.CreateAsync(Request(), default);
        var other = await _bookings.CreateAsync(Request(_secondService), default);
        // Fixed test table names only. Inject a real persistence failure after acceptance.
        var failureSql = table == "jobs"
            ? "CREATE TRIGGER fail_job_insert BEFORE INSERT ON jobs BEGIN SELECT RAISE(ABORT, 'test failure'); END;"
            : "CREATE TRIGGER fail_job_insert BEFORE INSERT ON job_status_history BEGIN SELECT RAISE(ABORT, 'test failure'); END;";
        await _db.Database.ExecuteSqlRawAsync(failureSql);
        Actor(_providerUser);
        await Assert.ThrowsAsync<DbUpdateException>(() => _bookings.AcceptAsync(first.BookingId, default));
        _db.ChangeTracker.Clear();
        Assert.All(await _db.Bookings.ToArrayAsync(), x => Assert.Equal(BookingStatuses.Pending, x.Status));
        Assert.Equal(2, await _db.BookingStatusHistory.CountAsync());
        Assert.Empty(await _db.Jobs.ToArrayAsync());
        Assert.Empty(await _db.JobStatusHistory.ToArrayAsync());
    }

    [Fact]
    public async Task HistoryFailureRollsBackJobTransition()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        await _db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_job_history BEFORE INSERT ON job_status_history BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        Actor(_customer);
        await Assert.ThrowsAsync<DbUpdateException>(() => JobService().DecideStartAsync(job.JobId,
            start.ActiveStartRequestId!.Value, true, null, default));
        _db.ChangeTracker.Clear();
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.SingleAsync()).Status);
        Assert.Single(await _db.JobStatusHistory.ToArrayAsync());
    }

    [Fact]
    public async Task JobHistoryIsAppendOnlyThroughEfIncludingDisabledChangeDetection()
    {
        _ = await AcceptedJobAsync();
        Actor(_providerUser);
        var history = await _db.JobStatusHistory.SingleAsync();
        _db.ChangeTracker.AutoDetectChangesEnabled = false;
        history.NewStatus = JobStatuses.Completed;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();
        history = await _db.JobStatusHistory.SingleAsync();
        _db.JobStatusHistory.Remove(history);
        Assert.Throws<InvalidOperationException>(() => _db.SaveChanges());
    }

    [Fact]
    public async Task StaleConcurrentWriterCannotOverwriteJobStatus()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        using var second = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).Options);
        var stale = await second.Jobs.SingleAsync();
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        stale.Status = JobStatuses.InProgress;
        stale.StartedAtUtc = stale.UpdatedAtUtc = DateTime.UtcNow;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal(2, await _db.JobStatusHistory.CountAsync());
    }

    [Fact]
    public async Task DuplicateJobPerBookingAndMismatchedProviderAreRejectedByDatabase()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        _db.Jobs.Add(new Job { JobId = Guid.NewGuid(), BookingId = job.BookingId,
            ProviderId = job.ProviderId, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();
        _db.Jobs.Add(new Job { JobId = Guid.NewGuid(), BookingId = job.BookingId,
            ProviderId = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task NullPreviousStatusCannotCreateANonInitialHistoryEntry()
    {
        var job = await AcceptedJobAsync();
        _db.JobStatusHistory.Add(new JobStatusHistory { HistoryId = Guid.NewGuid(), JobId = job.JobId,
            PreviousStatus = null, NewStatus = JobStatuses.Completed, CreatedAtUtc = DateTime.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task AcceptedReservationWithoutJobFailsClosed()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        var row = await _db.Bookings.SingleAsync(x => x.BookingId == booking.BookingId);
        row.Status = BookingStatuses.Accepted;
        row.AcceptedAtUtc = row.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        Assert.False((await new BookingJobState(_db).ReadAsync(_provider)).IsKnown);
    }
}
