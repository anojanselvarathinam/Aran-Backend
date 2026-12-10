using System.Security.Claims;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed class NearFixQuotationTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly HttpContextAccessor _http = new();
    private readonly QuotationService _quotations;
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _providerUser = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid();
    private readonly Guid _booking = Guid.NewGuid();
    private readonly Guid _job = Guid.NewGuid();

    public NearFixQuotationTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();

        var customerRole = Guid.NewGuid();
        var providerRole = Guid.NewGuid();
        var category = Guid.NewGuid();
        var service = Guid.NewGuid();
        _db.Roles.AddRange(
            new Role { RoleId = customerRole, RoleCode = "normal_user", Scope = "shared" },
            new Role { RoleId = providerRole, RoleCode = "service_provider", Scope = "nearfix" });
        _db.Users.AddRange(
            new User { UserId = _customer, LoginIdentifier = "customer@example.test",
                NormalizedLoginIdentifier = "customer@example.test", AccountStatus = "active" },
            new User { UserId = _providerUser, LoginIdentifier = "provider@example.test",
                NormalizedLoginIdentifier = "provider@example.test", AccountStatus = "active" });
        _db.UserRoles.AddRange(
            new UserRole { UserId = _customer, RoleId = customerRole },
            new UserRole { UserId = _providerUser, RoleId = providerRole });
        _db.Providers.Add(new Provider { ProviderId = _provider, UserId = _providerUser,
            DisplayName = "Test Provider", VerificationStatus = ProviderVerificationStatus.Verified,
            IsAvailable = true });
        _db.ServiceCategories.Add(new ServiceCategory { CategoryId = category, Name = "Testing", IsActive = true });
        _db.Services.Add(new ServiceCatalogEntry { ServiceId = service, CategoryId = category,
            Name = "Test Service", IsActive = true });
        _db.Bookings.Add(new Booking { BookingId = _booking, CustomerUserId = _customer,
            ProviderId = _provider, ServiceId = service, WorkDescription = "Test work",
            CustomerLatitude = 6.9271, CustomerLongitude = 79.8612,
            PreferredAtUtc = DateTime.UtcNow.AddDays(1), Status = BookingStatuses.Accepted,
            BookingType = BookingTypes.Advance, CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow, AcceptedAtUtc = DateTime.UtcNow });
        _db.Jobs.Add(new Job { JobId = _job, BookingId = _booking, ProviderId = _provider,
            Status = JobStatuses.Pending, CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow });
        _db.SaveChanges();
        _quotations = new QuotationService(_db, _http, TimeProvider.System);
    }

    private void Actor(Guid id) => _http.HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())], "test"))
    };

    [Fact]
    public async Task CreateAndApproveCalculatesServerAuthoritativeTotals()
    {
        Actor(_providerUser);
        var result = await _quotations.CreateAsync(_booking, new CreateQuotationRequest
        {
            Items =
            [
                new QuotationItemRequest { ItemType = QuotationItemTypes.Labour, Description = "Repair", AmountLkr = 60000m },
                new QuotationItemRequest { ItemType = QuotationItemTypes.Materials, Description = "Parts", AmountLkr = 20000m },
                new QuotationItemRequest { ItemType = QuotationItemTypes.Travel, Description = "Travel", AmountLkr = 1000m }
            ]
        }, default);

        Assert.Equal(81000m, result.CustomerTotalLkr);
        Assert.Equal(60000m, result.LabourTotalLkr);
        Assert.Equal(QuotationStatuses.AwaitingApproval, result.Status);

        Actor(_customer);
        var approved = await _quotations.DecideAsync(_booking, true, null, default);
        Assert.Equal(QuotationStatuses.Approved, approved.Status);
    }

    [Fact]
    public async Task RejectionRequiresMeaningfulReasonAndParticipantOwnership()
    {
        Actor(_providerUser);
        await _quotations.CreateAsync(_booking, new CreateQuotationRequest
        {
            Items =
            [
                new QuotationItemRequest { ItemType = QuotationItemTypes.Inspection, Description = "Check", AmountLkr = 500m }
            ]
        }, default);

        Actor(_customer);
        await Assert.ThrowsAsync<QuotationProblem>(() =>
            _quotations.DecideAsync(_booking, false, "No", default));

        var rejected = await _quotations.DecideAsync(
            _booking, false, "The scope is not acceptable", default);
        Assert.Equal(QuotationStatuses.Rejected, rejected.Status);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
