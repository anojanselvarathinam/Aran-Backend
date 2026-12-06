using System.Security.Claims;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

public sealed class DonationServiceOperationTests : IDisposable
{
    private static readonly DateTime InitialUtc = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly DonationRepository _repository;
    private readonly Guid _donorId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly MutableTimeProvider _clock = new(InitialUtc.AddDays(1));
    private readonly MutableAuthorizationService _authorization = new();
    private readonly HttpContextAccessor _http = new();

    public DonationServiceOperationTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands)
            .Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_donorId), User(_adminId));
        _db.SaveChanges();
        _repository = new DonationRepository(_db);
    }

    [Fact]
    public async Task CreateAndListOperations_UseAuthenticatedDonorAndReturnPrivacySafeResponses()
    {
        Actor(_donorId);
        var service = Service();

        var created = await service.CreateDonationAsync(CreateRequest(), _donorId);
        var mine = await service.GetMyDonationsAsync(_donorId);
        var retrieved = await service.GetDonationByIdAsync(created.Id, _donorId);

        Assert.Equal(DonationStatus.Pending, created.Status);
        Assert.Single(created.Items);
        Assert.Single(created.StatusHistory);
        Assert.Single(mine);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.DoesNotContain("DonorPhone", JsonSerializer.Serialize(created));
        Assert.DoesNotContain("CollectionAddress", JsonSerializer.Serialize(created));
    }

    [Fact]
    public async Task CreateOperation_RejectsCallerIdThatDiffersFromAuthenticatedSubject()
    {
        Actor(_donorId);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().CreateDonationAsync(CreateRequest(), Guid.NewGuid()));
        Assert.Empty(await _repository.GetByDonorUserIdAsync(_donorId));
    }

    [Fact]
    public async Task RetrieveOperation_RejectsNonOwnerWithoutAdminAuthorization()
    {
        var donation = await CreatePersistedDonationAsync();
        Actor(Guid.NewGuid());
        _authorization.AllowedPolicies.Clear();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetDonationByIdAsync(donation.Id, _http.HttpContext!.User.FindFirst("sub") is { } claim ? Guid.Parse(claim.Value) : Guid.Empty));
    }

    [Fact]
    public async Task UpdateOperation_UpdatesOwnedPendingDonation_AndRejectsNonPendingTransition()
    {
        Actor(_donorId);
        var donation = await CreatePersistedDonationAsync();
        var updated = await Service().UpdateOrWithdrawDonationAsync(donation.Id, _donorId, new UpdateDonationRequest
        {
            DonorName = "Updated synthetic donor",
            ClearEmail = true
        });

        Assert.Equal(DonationStatus.Pending, updated.Status);
        var stored = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal("Updated synthetic donor", stored.DonorName);
        Assert.Null(stored.DonorEmail);

        Actor(_adminId);
        var accepted = await Service().AdminReviewDonationAsync(donation.Id, _adminId,
            new ReviewDonationRequest { Status = DonationStatus.Accepted });
        Assert.Equal(DonationStatus.Accepted, accepted.Status);
        Actor(_donorId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().UpdateOrWithdrawDonationAsync(
            donation.Id, _donorId, new UpdateDonationRequest { DonorName = "Too late" }));
    }

    [Fact]
    public async Task WithdrawalOperation_ChangesStatusAndAppendsHistory()
    {
        Actor(_donorId);
        var donation = await CreatePersistedDonationAsync();

        var result = await Service().UpdateOrWithdrawDonationAsync(donation.Id, _donorId,
            new UpdateDonationRequest { Withdraw = true });

        Assert.Equal(DonationStatus.Withdrawn, result.Status);
        Assert.Equal(2, result.StatusHistory.Count);
        Assert.Equal(DonationStatus.Pending, result.StatusHistory[1].PreviousStatus);
        Assert.Equal(DonationStatus.Withdrawn, result.StatusHistory[1].NewStatus);
    }

    [Fact]
    public async Task AdminOperations_FilterAndReviewWithNormalizedReasonAndHistory()
    {
        var donation = await CreatePersistedDonationAsync();
        Actor(_adminId);

        var pending = await Service().AdminListDonationsAsync(DonationStatus.Pending, _adminId);
        var rejected = await Service().AdminReviewDonationAsync(donation.Id, _adminId,
            new ReviewDonationRequest { Status = DonationStatus.Rejected, Reason = "  Needs clarification  " });

        Assert.Single(pending);
        Assert.Equal(DonationStatus.Rejected, rejected.Status);
        Assert.Equal(2, rejected.StatusHistory.Count);
        Assert.Null(rejected.StatusHistory[1].Reason);
        var stored = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal("Needs clarification", stored.ReviewReason);
        Assert.Equal(_adminId, stored.StatusHistory.Last().ActorUserId);
    }

    [Fact]
    public async Task AdminReviewOperation_RejectsInvalidTransitionAndMissingDonation()
    {
        Actor(_adminId);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service().AdminReviewDonationAsync(
            Guid.NewGuid(), _adminId, new ReviewDonationRequest { Status = DonationStatus.Accepted }));

        var donation = await CreatePersistedDonationAsync();
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => Service().AdminReviewDonationAsync(
            donation.Id, _adminId, new ReviewDonationRequest { Status = DonationStatus.Rejected, Reason = " " }));
        var unchanged = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.Pending, unchanged.Status);
        Assert.Single(unchanged.StatusHistory);
    }

    [Fact]
    public async Task UpdateOperation_PropagatesStaleRepositoryConcurrencyConflict()
    {
        Actor(_donorId);
        var donation = await CreatePersistedDonationAsync();
        var racingRepository = new RacingDonationRepository(new UtcKindDonationRepository(_repository));
        var service = new DonationService(racingRepository, _http, _authorization, _clock);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdateOrWithdrawDonationAsync(
            donation.Id, _donorId, new UpdateDonationRequest { DonorName = "Stale edit" }));
        Assert.Equal("Concurrent edit", (await _repository.GetByIdAsync(donation.Id))!.DonorName);
    }

    private DonationService Service() => new(new UtcKindDonationRepository(_repository), _http, _authorization, _clock);

    private async Task<Donation> CreatePersistedDonationAsync()
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = _donorId, DonorName = "Synthetic donor", DonorPhone = "+94771234567",
            DonorEmail = "synthetic@example.test", CollectionAddress = "Synthetic collection point",
            DeliveryMethod = DonationDeliveryMethod.SelfDelivery, Status = DonationStatus.Pending,
            CreatedAtUtc = InitialUtc, UpdatedAtUtc = InitialUtc,
            Items = [new DonationItem { Id = Guid.NewGuid(), Name = "Rice", Category = DonationCategory.Food,
                Quantity = 2, UnitOfMeasurement = "kg" }]
        };
        donation.Items.Single().DonationId = donation.Id;
        donation.StatusHistory.Add(new DonationStatusHistory { Id = Guid.NewGuid(), DonationId = donation.Id,
            PreviousStatus = null, NewStatus = DonationStatus.Pending, ActorUserId = _donorId, TimestampUtc = InitialUtc });
        await _repository.CreateAsync(donation);
        return donation;
    }

    private static CreateDonationRequest CreateRequest() => new()
    {
        DonorName = "Synthetic donor", DonorPhone = "+94771234567", DonorEmail = "synthetic@example.test",
        CollectionAddress = "Synthetic collection point", DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
        Items = [new DonationItemRequest { Category = DonationCategory.Food, Name = "Rice", Quantity = 2, UnitOfMeasurement = "kg" }]
    };

    private static User User(Guid id) => new()
    {
        UserId = id, LoginIdentifier = $"{id:N}@example.test", NormalizedLoginIdentifier = $"{id:N}@EXAMPLE.TEST",
        AccountStatus = "active", CreatedAt = new DateTimeOffset(InitialUtc), UpdatedAt = new DateTimeOffset(InitialUtc)
    };

    private void Actor(Guid id) => _http.HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())], "test"))
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class MutableTimeProvider(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(nowUtc);
    }

    private sealed class MutableAuthorizationService : IAuthorizationService
    {
        public HashSet<string> AllowedPolicies { get; } = ["RescueLinkDonor", "SharedAdmin"];

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(AllowedPolicies.Contains(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());
    }

    // SQLite does not preserve DateTime.Kind. Normalize only in this test adapter to model
    // Npgsql's UTC timestamp behavior; production code still rejects non-UTC timestamps.
    private sealed class UtcKindDonationRepository(IDonationRepository inner) : IDonationRepository
    {
        public async Task<Donation?> GetByIdAsync(Guid donationId, CancellationToken cancellationToken = default)
        {
            var donation = await inner.GetByIdAsync(donationId, cancellationToken);
            if (donation is not null) MarkUtc(donation);
            return donation;
        }

        public async Task<IReadOnlyList<Donation>> GetByDonorUserIdAsync(Guid donorUserId, CancellationToken cancellationToken = default)
        {
            var donations = await inner.GetByDonorUserIdAsync(donorUserId, cancellationToken);
            foreach (var donation in donations) MarkUtc(donation);
            return donations;
        }

        public async Task<IReadOnlyList<Donation>> GetForAdministrativeReviewAsync(DonationStatus? status = null, CancellationToken cancellationToken = default)
        {
            var donations = await inner.GetForAdministrativeReviewAsync(status, cancellationToken);
            foreach (var donation in donations) MarkUtc(donation);
            return donations;
        }

        public Task CreateAsync(Donation donation, CancellationToken cancellationToken = default) => inner.CreateAsync(donation, cancellationToken);
        public Task UpdateAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) => inner.UpdateAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);
        public Task SaveAdministrativeReviewAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) => inner.SaveAdministrativeReviewAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);

        private static void MarkUtc(Donation donation)
        {
            donation.CreatedAtUtc = DateTime.SpecifyKind(donation.CreatedAtUtc, DateTimeKind.Utc);
            donation.UpdatedAtUtc = DateTime.SpecifyKind(donation.UpdatedAtUtc, DateTimeKind.Utc);
            foreach (var history in donation.StatusHistory)
                history.TimestampUtc = DateTime.SpecifyKind(history.TimestampUtc, DateTimeKind.Utc);
        }
    }

    private sealed class RacingDonationRepository(IDonationRepository inner) : IDonationRepository
    {
        public async Task<Donation?> GetByIdAsync(Guid donationId, CancellationToken cancellationToken = default)
        {
            var stale = await inner.GetByIdAsync(donationId, cancellationToken);
            if (stale is null) return null;
            var concurrent = await inner.GetByIdAsync(donationId, cancellationToken) ?? throw new InvalidOperationException();
            concurrent.UpdatedAtUtc = concurrent.UpdatedAtUtc.AddTicks(10);
            concurrent.DonorName = "Concurrent edit";
            await inner.UpdateAsync(concurrent, concurrent.Status, stale.UpdatedAtUtc, cancellationToken);
            return stale;
        }

        public Task<IReadOnlyList<Donation>> GetByDonorUserIdAsync(Guid donorUserId, CancellationToken cancellationToken = default) => inner.GetByDonorUserIdAsync(donorUserId, cancellationToken);
        public Task<IReadOnlyList<Donation>> GetForAdministrativeReviewAsync(DonationStatus? status = null, CancellationToken cancellationToken = default) => inner.GetForAdministrativeReviewAsync(status, cancellationToken);
        public Task CreateAsync(Donation donation, CancellationToken cancellationToken = default) => inner.CreateAsync(donation, cancellationToken);
        public Task UpdateAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) => inner.UpdateAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);
        public Task SaveAdministrativeReviewAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) => inner.SaveAdministrativeReviewAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);
    }
}
