using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

// SQLite checks application behavior; PostgreSQL locking, RLS and partial-index
// enforcement require a separate real-PostgreSQL integration environment.
public sealed partial class NearFixBookingTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly HttpContextAccessor _http = new();
    private readonly BookingService _bookings;
    private readonly Guid _customer = Guid.NewGuid(), _otherCustomer = Guid.NewGuid(), _providerUser = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid(), _service = Guid.NewGuid(), _secondService = Guid.NewGuid();
    private readonly Guid _servicePriceVersion = Guid.NewGuid(), _secondServicePriceVersion = Guid.NewGuid();

    public NearFixBookingTests()
    {
        _connection.Open(); SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        var customerRole = Guid.NewGuid(); var providerRole = Guid.NewGuid(); var category = Guid.NewGuid();
        _db.Roles.AddRange(new Role { RoleId = customerRole, RoleCode = "normal_user", Scope = "shared" },
            new Role { RoleId = providerRole, RoleCode = "service_provider", Scope = "nearfix" });
        foreach (var id in new[] { _customer, _otherCustomer, _providerUser })
            _db.Users.Add(new User { UserId = id, LoginIdentifier = $"{id}@example.test",
                NormalizedLoginIdentifier = $"{id}@example.test", AccountStatus = "active" });
        _db.UserRoles.AddRange(new UserRole { UserId = _customer, RoleId = customerRole },
            new UserRole { UserId = _otherCustomer, RoleId = customerRole },
            new UserRole { UserId = _providerUser, RoleId = providerRole });
        _db.Providers.Add(new Provider { ProviderId = _provider, UserId = _providerUser,
            DisplayName = "Provider", Latitude = 0, Longitude = 0, ServiceRadiusKm = 30,
            VerificationStatus = ProviderVerificationStatus.Verified, IsAvailable = true });
        _db.ServiceCategories.Add(new ServiceCategory { CategoryId = category, Name = "Cleaning", IsActive = true });
        _db.Services.AddRange(new ServiceCatalogEntry { ServiceId = _service, CategoryId = category,
            Name = "Home cleaning", IsActive = true, FixedLabourChargeLkr = 5000m,
            LabourPriceVersionId = _servicePriceVersion }, new ServiceCatalogEntry { ServiceId = _secondService,
            CategoryId = category, Name = "Office cleaning", IsActive = true,
            FixedLabourChargeLkr = 3000m, LabourPriceVersionId = _secondServicePriceVersion });
        _db.ServiceLabourChargeVersions.AddRange(
            new ServiceLabourChargeVersion { VersionId = _servicePriceVersion, ServiceId = _service,
                AmountLkr = 5000m, ChangedByAdminUserId = Guid.NewGuid(), EffectiveAtUtc = DateTime.UtcNow.AddDays(-1) },
            new ServiceLabourChargeVersion { VersionId = _secondServicePriceVersion, ServiceId = _secondService,
                AmountLkr = 3000m, ChangedByAdminUserId = Guid.NewGuid(), EffectiveAtUtc = DateTime.UtcNow.AddDays(-1) });
        _db.ProviderServices.AddRange(new ProviderServiceRegistration { ProviderId = _provider,
            ServiceId = _service, IsActive = true }, new ProviderServiceRegistration { ProviderId = _provider,
            ServiceId = _secondService, IsActive = true });
        _db.SaveChanges();
        _bookings = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new BookingJobState(_db), _http, TimeProvider.System, new JobLifecycle(_db));
    }

    private void Actor(Guid id) => _http.HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())], "test"))
    };

    private BookingWriteRequest Request(Guid? service = null, double latitude = 0)
    {
        var price = _db.Services.Single(x => x.ServiceId == (service ?? _service));
        return new() { ProviderId = _provider, ServiceId = price.ServiceId, WorkDescription = "Repair sink",
            CustomerLatitude = latitude, CustomerLongitude = 0, PreferredAtUtc = DateTime.UtcNow.AddHours(30),
            VisibleLabourChargeLkr = price.FixedLabourChargeLkr, LabourPriceVersionId = price.LabourPriceVersionId };
    }

    [Fact]
    public async Task ScheduledBookingUsesRequestedLocalServiceTime()
    {
        Actor(_customer);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");
        var localDate = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date.AddDays(1);
        var localServiceTime = DateTime.SpecifyKind(localDate.AddHours(10), DateTimeKind.Unspecified);
        var requestedUtc = TimeZoneInfo.ConvertTimeToUtc(localServiceTime, zone);
        var bit = 1 << (((int)localServiceTime.DayOfWeek + 6) % 7);
        _db.ProviderSchedules.Add(new ProviderSchedule { ProviderId = _provider, WorkingDaysMask = bit,
            StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(11, 0), TimeZone = "Asia/Colombo",
            Version = 1, UpdatedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync();
        BookingWriteRequest At(DateTime at) => new() { ProviderId = _provider, ServiceId = _service,
            WorkDescription = "Repair sink", CustomerLatitude = 0, CustomerLongitude = 0,
            PreferredAtUtc = at, VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _servicePriceVersion };
        Assert.Equal(BookingStatuses.Pending, (await _bookings.CreateAsync(At(requestedUtc), default)).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.CreateAsync(At(requestedUtc.AddHours(3)), default))).Status);
    }

    [Fact]
    public async Task CreationChecksServiceCoverageAvailabilityAndPersistedRole()
    {
        Actor(_customer);
        var created = await _bookings.CreateAsync(Request(), default);
        Assert.Equal(BookingStatuses.Pending, created.Status);
        Assert.Single(await _db.BookingStatusHistory.Where(x => x.BookingId == created.BookingId).ToListAsync());
        Assert.Equal(BookingStatuses.Pending, (await _bookings.CreateAsync(Request(_secondService), default)).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(latitude: 1), default))).Status);
        _db.ProviderServices.Single(x => x.ServiceId == _service).IsActive = false;
        await _db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
        Actor(_providerUser);
        Assert.Equal(403, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
    }

    [Fact]
    public async Task LabourPriceIsAdminVersionedCustomerConfirmedAndSnapshottedAcrossJobs()
    {
        var admin = await AdminActorAsync();
        var prices = new ServiceLabourChargeService(_db, _http, TimeProvider.System,
            new AuditLogService(_db, TimeProvider.System));
        Actor(admin);
        var first = await prices.UpdateAsync(_service, new LabourChargeUpdateRequest { AmountLkr = 6200m }, default);
        Assert.Equal(6200m, first.AmountLkr);
        Assert.Equal(2, (await prices.HistoryAsync(_service, default)).Length);
        Assert.Single(await _db.AuditLogs.ToListAsync());

        Actor(_customer);
        var staleRequest = Request();
        Actor(admin);
        var second = await prices.UpdateAsync(_service, new LabourChargeUpdateRequest { AmountLkr = 7000m }, default);
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(
            () => _bookings.CreateAsync(staleRequest, default))).Status);
        var booking = await _bookings.CreateAsync(Request(), default);
        Assert.Equal(7000m, booking.AgreedLabourChargeLkr);
        Assert.Equal(second.VersionId, booking.LabourPriceVersionId);

        Actor(admin);
        await prices.UpdateAsync(_service, new LabourChargeUpdateRequest { AmountLkr = 8000m }, default);
        Actor(_providerUser);
        await _bookings.AcceptAsync(booking.BookingId, default);
        var job = await _db.Jobs.SingleAsync(x => x.BookingId == booking.BookingId);
        var amount = await _db.JobFinancialAmounts.SingleAsync(x => x.JobId == job.JobId);
        Assert.Equal(7000m, amount.LabourLkr);
        Assert.Equal(second.VersionId, amount.LabourPriceVersionId);
        Actor(admin);
        Assert.Equal(4, (await prices.HistoryAsync(_service, default)).Length);
    }

    [Fact]
    public async Task UnconfiguredAndInvalidLabourPricesAreRejected()
    {
        var admin = await AdminActorAsync();
        var prices = new ServiceLabourChargeService(_db, _http, TimeProvider.System,
            new AuditLogService(_db, TimeProvider.System));
        Actor(admin);
        foreach (var amount in new decimal?[] { null, 0m, -1m, 1.001m, 10000000000m })
            await Assert.ThrowsAsync<ValidationException>(() => prices.UpdateAsync(_service,
                new LabourChargeUpdateRequest { AmountLkr = amount }, default));
        _db.Services.Single(x => x.ServiceId == _service).FixedLabourChargeLkr = null;
        _db.Services.Single(x => x.ServiceId == _service).LabourPriceVersionId = null;
        await _db.SaveChangesAsync();
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(
            () => _bookings.CreateAsync(Request(), default))).Status);
        Actor(_providerUser);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => prices.UpdateAsync(_service,
            new LabourChargeUpdateRequest { AmountLkr = 5000m }, default));
    }

    [Fact]
    public async Task AcceptanceRejectsOtherPendingAndBusyBlocksAllServices()
    {
        Actor(_customer);
        var first = await _bookings.CreateAsync(Request(), default);
        var second = await _bookings.CreateAsync(Request(_secondService), default);
        Actor(_providerUser);
        var accepted = await _bookings.AcceptAsync(first.BookingId, default);
        Assert.Equal(BookingStatuses.Accepted, accepted.Status);
        Assert.Equal(BookingStatuses.Rejected, (await _db.Bookings.SingleAsync(x => x.BookingId == second.BookingId)).Status);
        var job = await _db.Jobs.SingleAsync(x => x.BookingId == first.BookingId);
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.AcceptAsync(second.BookingId, default))).Status);
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(_secondService), default))).Status);
    }

    [Fact]
    public async Task CancellationReleasesJobAndPreservesHistory()
    {
        Actor(_customer);
        var created = await _bookings.CreateAsync(Request(), default);
        Actor(_providerUser);
        await _bookings.AcceptAsync(created.BookingId, default);
        var cancelled = await _bookings.CancelAsync(created.BookingId, "Cannot attend", default);
        Assert.Equal(BookingStatuses.Cancelled, cancelled.Status);
        Assert.Equal(JobStatuses.Cancelled, (await _db.Jobs.SingleAsync()).Status);
        Assert.Null((await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Equal(3, await _db.BookingStatusHistory.CountAsync(x => x.BookingId == created.BookingId));
        Assert.Equal(2, await _db.JobStatusHistory.CountAsync());
    }

    [Fact]
    public async Task OwnershipAndMessageReadAreEnforced()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        var message = await _bookings.SendAsync(booking.BookingId, "Please bring tools", default);
        Assert.Equal(404, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.MarkReadAsync(booking.BookingId, message.MessageId, default))).Status);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.ReadAsync(booking.BookingId, false, default))).Status);
        Actor(_providerUser);
        var read = await _bookings.MarkReadAsync(booking.BookingId, message.MessageId, default);
        Assert.True(read.IsRead);
        Assert.Equal(read.ReadAtUtc, (await _bookings.MarkReadAsync(booking.BookingId, message.MessageId, default)).ReadAtUtc);
    }

    [Fact]
    public async Task ExpiredRequestCannotBeAcceptedAndAppearsInDashboard()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        var row = await _db.Bookings.SingleAsync(x => x.BookingId == booking.BookingId);
        row.CreatedAtUtc = DateTime.UtcNow.AddHours(-25);
        row.UpdatedAtUtc = row.CreatedAtUtc;
        await _db.SaveChangesAsync();
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.AcceptAsync(booking.BookingId, default))).Status);
        Assert.Equal(1, (await _bookings.DashboardAsync(true, default)).Expired);
        Assert.Contains(await _bookings.HistoryAsync(booking.BookingId, 1, 20, default), x => x.NewStatus == BookingStatuses.Expired);
    }

    [Fact]
    public async Task CoverageBoundaryAndProviderStateFailClosed()
    {
        Actor(_customer);
        var boundary = 30_000d / 6_371_000d * 180d / Math.PI;
        Assert.Equal(BookingStatuses.Pending, (await _bookings.CreateAsync(Request(latitude: boundary), default)).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() =>
            _bookings.CreateAsync(Request(latitude: boundary + 0.0001), default))).Status);
        var provider = await _db.Providers.SingleAsync(x => x.ProviderId == _provider);
        provider.ServiceRadiusKm = null; await _db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
        provider.ServiceRadiusKm = 30; provider.IsAvailable = false; await _db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
        provider.IsAvailable = true; provider.VerificationStatus = ProviderVerificationStatus.Pending; await _db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
        provider.VerificationStatus = ProviderVerificationStatus.Verified;
        _db.Users.Single(x => x.UserId == _providerUser).AccountStatus = "suspended";
        await _db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.CreateAsync(Request(), default))).Status);
    }

    [Fact]
    public async Task PendingEditAndCancellationPreserveOwnership()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        var edited = await _bookings.EditAsync(booking.BookingId, new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _secondService, WorkDescription = "Fix taps",
            CustomerLatitude = 0, CustomerLongitude = 0, PreferredAtUtc = DateTime.UtcNow.AddHours(30),
            VisibleLabourChargeLkr = 3000m, LabourPriceVersionId = _secondServicePriceVersion
        }, default);
        Assert.Equal(_secondService, edited.ServiceId);
        Assert.Single((await _bookings.ListAsync(false, 1, 1, BookingStatuses.Pending, default)).Items);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.EditAsync(booking.BookingId, Request(), default))).Status);
        Actor(_customer);
        var cancelled = await _bookings.CancelAsync(booking.BookingId, "No longer needed", default);
        Assert.Equal(BookingStatuses.Cancelled, cancelled.Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.EditAsync(booking.BookingId, Request(), default))).Status);
        Assert.Equal(1, (await _bookings.DashboardAsync(false, default)).Cancelled);
    }

    [Fact]
    public async Task UnknownJobStateRejectsCreation()
    {
        Actor(_customer);
        var unavailable = new BookingService(_db, new ProviderAvailabilityStore(_db),
            new SyntheticProviderJobState { Default = ProviderJobState.Unavailable }, _http, TimeProvider.System, new JobLifecycle(_db));
        Assert.Equal(503, (await Assert.ThrowsAsync<BookingProblem>(() => unavailable.CreateAsync(Request(), default))).Status);
    }

    [Fact]
    public async Task FailedAcceptanceLeavesPendingBookingAndHistoryUntouched()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        _db.ProviderServices.Single(x => x.ServiceId == _service).IsActive = false;
        await _db.SaveChangesAsync();
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<BookingProblem>(() => _bookings.AcceptAsync(booking.BookingId, default))).Status);
        Assert.Equal(BookingStatuses.Pending, (await _db.Bookings.AsNoTracking().SingleAsync(x => x.BookingId == booking.BookingId)).Status);
        Assert.Single(await _db.BookingStatusHistory.Where(x => x.BookingId == booking.BookingId).ToListAsync());
    }

    [Fact]
    public async Task PartialUniqueIndexRejectsTwoActiveJobsAcrossServicesInSqlite()
    {
        Actor(_customer);
        var first = await _bookings.CreateAsync(Request(), default);
        var second = await _bookings.CreateAsync(Request(_secondService), default);
        var now = DateTime.UtcNow;
        var rows = await _db.Bookings.Where(x => x.BookingId == first.BookingId || x.BookingId == second.BookingId).ToArrayAsync();
        foreach (var row in rows)
        {
            row.Status = BookingStatuses.Accepted;
            row.AcceptedAtUtc = now;
            row.UpdatedAtUtc = now;
            _db.Jobs.Add(new Job { JobId = Guid.NewGuid(), BookingId = row.BookingId,
                ProviderId = row.ProviderId, CreatedAtUtc = now, UpdatedAtUtc = now });
        }
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }
}
