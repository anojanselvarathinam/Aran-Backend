using System.Security.Claims;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aran.UnitTests;

/// <summary>Operation tests use only a private SQLite connection; no host startup or external database is involved.</summary>
public sealed class InventoryServiceOperationTests
{
    private static readonly DateTime At = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListReliefHubs_ReturnsOnlyActivePrivacySafeResults()
    {
        await using var fixture = new Fixture();
        var active = Hub("Public hub");
        var inactive = Hub("Closed hub"); inactive.IsActive = false;
        await fixture.Repository.CreateHubAsync(active);
        await fixture.Repository.CreateHubAsync(inactive);

        var result = await fixture.Service.ListReliefHubsAsync();

        var hub = Assert.Single(result);
        Assert.Equal(active.Id, hub.Id);
        Assert.DoesNotContain("Synthetic private street", System.Text.Json.JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task AdminCreateReliefHub_CreatesValidatedHubAndReturnsPrivacySafeResponse()
    {
        await using var fixture = new Fixture();
        var result = await fixture.Service.AdminCreateReliefHubAsync(new CreateReliefHubRequest
        {
            Name = " New hub ", Address = " Synthetic private street ", District = " Colombo ",
            ContactPhone = "+94770000000"
        }, fixture.AdminId);

        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal("New hub", result.Name);
        Assert.DoesNotContain("Address", typeof(ReliefHubResponse).GetProperties().Select(x => x.Name));
        Assert.Equal("New hub", (await fixture.Repository.GetHubByIdAsync(result.Id))!.Name);
    }

    [Fact]
    public async Task AdminUpdateReliefHub_ReplacesFieldsAndRejectsUnauthorizedIdentity()
    {
        await using var fixture = new Fixture();
        var hub = Hub("Before"); await fixture.Repository.CreateHubAsync(hub);
        var response = await fixture.Service.AdminUpdateReliefHubAsync(hub.Id, new UpdateReliefHubRequest
        {
            Name = "After", Address = "Replacement private address", District = "Galle", IsActive = true,
            Latitude = null, Longitude = null, ContactEmail = null
        }, fixture.AdminId);

        Assert.Equal("After", response.Name);
        Assert.Equal("After", (await fixture.Repository.GetHubByIdAsync(hub.Id))!.Name);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.AdminUpdateReliefHubAsync(
            hub.Id, new UpdateReliefHubRequest { Name = "No", Address = "No", District = "No", IsActive = true }, Guid.NewGuid()));
        fixture.Service = fixture.CreateService(fixture.Repository, authorizationAllowed: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.AdminGetHubInventoryAsync(hub.Id, fixture.AdminId));
    }

    [Fact]
    public async Task AdminGetHubInventory_ReturnsItemsForVerifiedHub()
    {
        await using var fixture = new Fixture();
        var hub = Hub("Stock hub"); var item = Item(hub.Id, 12m);
        await fixture.Repository.CreateHubAsync(hub);
        fixture.Db.InventoryItems.Add(item); await fixture.Db.SaveChangesAsync();

        var result = await fixture.Service.AdminGetHubInventoryAsync(hub.Id, fixture.AdminId);

        var response = Assert.Single(result);
        Assert.Equal(item.Id, response.Id);
        Assert.Equal(12m, response.AvailableQuantity);
    }

    [Fact]
    public async Task AdminRecordPhysicalReceipt_UsesTrustedDonationAndAtomicallyRecordsReceipt()
    {
        await using var fixture = new Fixture();
        var donation = Donation(fixture.DonorId, 5m);
        await fixture.SeedDonationAsync(donation, DonationStatus.Accepted);
        var hub = Hub("Receipt hub"); var inventory = Item(hub.Id, 2m);
        await fixture.Repository.CreateHubAsync(hub);
        fixture.Db.InventoryItems.Add(inventory); await fixture.Db.SaveChangesAsync();

        var response = await fixture.Service.AdminRecordPhysicalReceiptAsync(new CreateInventoryReceiptRequest
        {
            ReliefHubId = hub.Id, DonationId = donation.Id, DonationItemId = donation.Items.Single().Id,
            ReceivedQuantity = 3m, ReceiptOperationReference = "  receipt-01  "
        }, fixture.AdminId);

        Assert.Equal("receipt-01", response.ReceiptOperationReference);
        Assert.Equal(5m, (await fixture.Repository.GetInventoryItemByIdAsync(inventory.Id))!.AvailableQuantity);
        Assert.Single(await fixture.Repository.GetTransactionsByInventoryItemIdAsync(inventory.Id));
        Assert.Equal(DonationStatus.PartiallyReceived, (await fixture.Donations.GetByIdAsync(donation.Id))!.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.AdminRecordPhysicalReceiptAsync(
            new CreateInventoryReceiptRequest
            {
                ReliefHubId = hub.Id, DonationId = donation.Id, DonationItemId = donation.Items.Single().Id,
                ReceivedQuantity = 1m, ReceiptOperationReference = "RECEIPT-01"
            }, fixture.AdminId));
    }

    [Fact]
    public async Task AdminRecordFirstPhysicalReceipt_CreatesMatchingInventoryItemAndReceiptTogether()
    {
        await using var fixture = new Fixture();
        var donation = Donation(fixture.DonorId, 5m);
        await fixture.SeedDonationAsync(donation, DonationStatus.Accepted);
        var hub = Hub("First receipt hub");
        await fixture.Repository.CreateHubAsync(hub);

        var response = await fixture.Service.AdminRecordPhysicalReceiptAsync(new CreateInventoryReceiptRequest
        {
            ReliefHubId = hub.Id, DonationId = donation.Id, DonationItemId = donation.Items.Single().Id,
            ReceivedQuantity = 5m, ReceiptOperationReference = "first-receipt"
        }, fixture.AdminId);

        var item = Assert.Single(await fixture.Repository.GetInventoryItemsByHubIdAsync(hub.Id));
        Assert.Equal("Rice", item.Name);
        Assert.Equal(DonationCategory.Food, item.Category);
        Assert.Equal("kg", item.UnitOfMeasurement);
        Assert.Equal(5m, item.AvailableQuantity);
        Assert.Equal(item.Id, response.InventoryItemId);
        Assert.Single(await fixture.Repository.GetTransactionsByInventoryItemIdAsync(item.Id));
        Assert.Single(await fixture.Repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id));
    }

    [Fact]
    public async Task AdminAllocateInventory_RequiresPersistedApprovalAndConservesStock()
    {
        await using var fixture = new Fixture();
        var hub = Hub("Allocation hub"); var item = Item(hub.Id, 10m);
        var reliefRequest = ApprovedRequest(ReliefRequestStatus.Approved, 4m);
        await fixture.Repository.CreateHubAsync(hub);
        fixture.Db.InventoryItems.Add(item); fixture.Db.ReliefRequests.Add(reliefRequest); await fixture.Db.SaveChangesAsync();

        var response = await fixture.Service.AdminAllocateInventoryAsync(new CreateInventoryAllocationRequest
        {
            InventoryItemId = item.Id, ReliefRequestId = reliefRequest.Id, Quantity = 3m
        }, fixture.AdminId);

        Assert.Equal(reliefRequest.Id, response.ReliefRequestId);
        var changed = await fixture.Repository.GetInventoryItemByIdAsync(item.Id);
        Assert.Equal(7m, changed!.AvailableQuantity);
        Assert.Equal(3m, changed.ReservedQuantity);
        Assert.Equal(0m, changed.DistributedQuantity);
        reliefRequest.Status = ReliefRequestStatus.Submitted;
        fixture.Db.ReliefRequests.Update(reliefRequest); await fixture.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.AdminAllocateInventoryAsync(
            new CreateInventoryAllocationRequest { InventoryItemId = item.Id, ReliefRequestId = reliefRequest.Id, Quantity = 1m }, fixture.AdminId));
    }

    [Fact]
    public async Task AdminInitiateInventoryTransfer_CreatesPendingIntentWithoutChangingStock()
    {
        await using var fixture = new Fixture();
        var source = Hub("Source"); var destination = Hub("Destination"); var item = Item(source.Id, 8m);
        await fixture.Repository.CreateHubAsync(source); await fixture.Repository.CreateHubAsync(destination);
        fixture.Db.InventoryItems.Add(item); await fixture.Db.SaveChangesAsync();

        var response = await fixture.Service.AdminInitiateInventoryTransferAsync(new CreateInventoryTransferRequest
        {
            SourceInventoryItemId = item.Id, SourceReliefHubId = source.Id,
            DestinationReliefHubId = destination.Id, Quantity = 2m
        }, fixture.AdminId);

        Assert.Equal(InventoryTransferStatus.Pending, response.Status);
        Assert.Equal(8m, (await fixture.Repository.GetInventoryItemByIdAsync(item.Id))!.AvailableQuantity);
        Assert.Single(await fixture.Repository.GetTransfersByHubIdAsync(source.Id));
    }

    [Fact]
    public async Task AdminOperations_RejectInvalidInputAndPropagateRepositoryConcurrencyConflicts()
    {
        await using var fixture = new Fixture();
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() =>
            fixture.Service.AdminCreateReliefHubAsync(new CreateReliefHubRequest { Name = " ", Address = "A", District = "D" }, fixture.AdminId));

        var hub = Hub("Concurrency hub"); await fixture.Repository.CreateHubAsync(hub);
        fixture.Service = fixture.CreateService(new ConflictOnHubUpdateRepository(fixture.Repository));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fixture.Service.AdminUpdateReliefHubAsync(hub.Id,
            new UpdateReliefHubRequest { Name = "Updated", Address = "Address", District = "District", IsActive = true }, fixture.AdminId));
    }

    private static ReliefHub Hub(string name) => new()
    {
        Id = Guid.NewGuid(), Name = name, Address = "Synthetic private street", District = "Colombo",
        IsActive = true, CreatedAtUtc = At, UpdatedAtUtc = At
    };

    private static InventoryItem Item(Guid hubId, decimal available) => new()
    {
        Id = Guid.NewGuid(), ReliefHubId = hubId, Name = "Rice", Category = DonationCategory.Food,
        UnitOfMeasurement = "kg", AvailableQuantity = available, ReservedQuantity = 0m,
        DistributedQuantity = 0m, UpdatedAtUtc = At
    };

    private static Donation Donation(Guid donorId, decimal quantity)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = donorId, DonorName = "Synthetic donor", DonorPhone = "+94770000000",
            CollectionAddress = "Synthetic address", DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
            Status = DonationStatus.Pending, CreatedAtUtc = At, UpdatedAtUtc = At
        };
        donation.Items.Add(new DonationItem
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, Category = DonationCategory.Food,
            Name = "Rice", Quantity = quantity, UnitOfMeasurement = "kg"
        });
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = null,
            NewStatus = DonationStatus.Pending, ActorUserId = donorId, TimestampUtc = At
        });
        return donation;
    }

    private static ReliefRequest ApprovedRequest(ReliefRequestStatus status, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), OwnerId = "synthetic-owner", AffectedPersonCount = 1,
        LocationDescription = "Synthetic location", Status = status,
        Items = [new ReliefRequestItem { Id = Guid.NewGuid(), Category = "Food", ItemName = "Rice", Unit = "kg", Quantity = quantity }]
    };

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private readonly TimeProvider _clock = new FixedTimeProvider(At.AddDays(1));
        private readonly IHttpContextAccessor _httpContext = new HttpContextAccessor();
        public AranDbContext Db { get; }
        public InventoryRepository Repository { get; }
        public DonationRepository Donations { get; }
        public InventoryService Service { get; set; }
        public Guid AdminId { get; } = Guid.NewGuid();
        public Guid DonorId { get; } = Guid.NewGuid();

        public Fixture()
        {
            _connection.Open();
            SqliteTestCompatibility.Register(_connection);
            var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
            Db = new AranDbContext(options);
            Db.Database.EnsureCreated();
            Db.Users.Add(NewUser(AdminId));
            Db.SaveChanges();
            Repository = new InventoryRepository(Db, _clock);
            Donations = new DonationRepository(Db);
            SetActor(AdminId);
            Service = CreateService(Repository);
        }

        public InventoryService CreateService(IInventoryRepository repository, bool authorizationAllowed = true) => new(repository, Donations, Db,
            _httpContext, new TestAuthorization(authorizationAllowed), new LoggerModuleAudit(NullLogger<LoggerModuleAudit>.Instance), _clock);

        public void SetActor(Guid actorId) => _httpContext.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", actorId.ToString("D"))], "test"))
        };

        public async Task SeedDonationAsync(Donation donation, DonationStatus? reviewStatus = null)
        {
            Db.Users.Add(NewUser(donation.DonorUserId));
            await Donations.CreateAsync(donation);
            if (reviewStatus.HasValue)
            {
                var saved = (await Donations.GetByIdAsync(donation.Id))!;
                // SQLite does not preserve DateTime.Kind; restore the UTC contract expected by the repository.
                saved.CreatedAtUtc = DateTime.SpecifyKind(saved.CreatedAtUtc, DateTimeKind.Utc);
                saved.UpdatedAtUtc = DateTime.SpecifyKind(saved.UpdatedAtUtc, DateTimeKind.Utc);
                foreach (var history in saved.StatusHistory)
                    history.TimestampUtc = DateTime.SpecifyKind(history.TimestampUtc, DateTimeKind.Utc);
                saved.Status = reviewStatus.Value;
                saved.UpdatedAtUtc = At.AddMinutes(1);
                saved.StatusHistory.Add(new DonationStatusHistory
                {
                    Id = Guid.NewGuid(), DonationId = saved.Id, PreviousStatus = DonationStatus.Pending,
                    NewStatus = reviewStatus.Value, ActorUserId = AdminId, TimestampUtc = saved.UpdatedAtUtc
                });
                await Donations.SaveAdministrativeReviewAsync(saved, DonationStatus.Pending, At);
            }
        }

        private static User NewUser(Guid id) => new()
        {
            UserId = id, LoginIdentifier = $"{id:N}@test.local", NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL",
            AccountStatus = "active", CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At)
        };

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync(); await _connection.DisposeAsync();
        }
    }

    private sealed class TestAuthorization(bool allowed) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(allowed && policyName == "SharedAdmin" ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private sealed class ConflictOnHubUpdateRepository(IInventoryRepository inner) : IInventoryRepository
    {
        public Task<ReliefHub?> GetHubByIdAsync(Guid id, CancellationToken ct = default) => inner.GetHubByIdAsync(id, ct);
        public Task<IReadOnlyList<ReliefHub>> ListHubsAsync(bool? active = null, CancellationToken ct = default) => inner.ListHubsAsync(active, ct);
        public Task CreateHubAsync(ReliefHub hub, CancellationToken ct = default) => inner.CreateHubAsync(hub, ct);
        public Task UpdateHubAsync(ReliefHub hub, bool expectedIsActive, DateTime expectedUpdatedAtUtc, CancellationToken ct = default) =>
            Task.FromException(new DbUpdateConcurrencyException("simulated repository conflict"));
        public Task<InventoryItem?> GetInventoryItemByIdAsync(Guid id, CancellationToken ct = default) => inner.GetInventoryItemByIdAsync(id, ct);
        public Task<IReadOnlyList<InventoryItem>> GetInventoryItemsByHubIdAsync(Guid id, CancellationToken ct = default) => inner.GetInventoryItemsByHubIdAsync(id, ct);
        public Task<IReadOnlyList<InventoryItem>> FindMatchingInventoryItemsAsync(Guid id, DonationCategory category, string name, string unit, CancellationToken ct = default) => inner.FindMatchingInventoryItemsAsync(id, category, name, unit, ct);
        public Task<IReadOnlyList<InventoryTransaction>> GetTransactionsByInventoryItemIdAsync(Guid id, CancellationToken ct = default) => inner.GetTransactionsByInventoryItemIdAsync(id, ct);
        public Task<bool> ReceiptOperationReferenceExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default) => inner.ReceiptOperationReferenceExistsAsync(key, ct);
        public Task<IReadOnlyList<InventoryReceipt>> GetReceiptsByDonationItemAsync(Guid donationId, Guid itemId, CancellationToken ct = default) => inner.GetReceiptsByDonationItemAsync(donationId, itemId, ct);
        public Task RecordPhysicalReceiptAtomicallyAsync(InventoryReceipt receipt, InventoryTransaction transaction, decimal available, decimal reserved, decimal distributed, decimal donated, decimal previous, CancellationToken ct = default, InventoryItem? inventoryItemToCreate = null) => inner.RecordPhysicalReceiptAtomicallyAsync(receipt, transaction, available, reserved, distributed, donated, previous, ct, inventoryItemToCreate);
        public Task<InventoryAllocation?> GetAllocationByIdAsync(Guid id, CancellationToken ct = default) => inner.GetAllocationByIdAsync(id, ct);
        public Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByInventoryItemIdAsync(Guid id, CancellationToken ct = default) => inner.GetAllocationsByInventoryItemIdAsync(id, ct);
        public Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByReliefRequestIdAsync(Guid id, CancellationToken ct = default) => inner.GetAllocationsByReliefRequestIdAsync(id, ct);
        public Task CreateAllocationAtomicallyAsync(InventoryAllocation allocation, InventoryTransaction transaction, decimal available, decimal reserved, decimal distributed, CancellationToken ct = default) => inner.CreateAllocationAtomicallyAsync(allocation, transaction, available, reserved, distributed, ct);
        public Task<InventoryTransfer?> GetTransferByIdAsync(Guid id, CancellationToken ct = default) => inner.GetTransferByIdAsync(id, ct);
        public Task<IReadOnlyList<InventoryTransfer>> GetTransfersByHubIdAsync(Guid id, CancellationToken ct = default) => inner.GetTransfersByHubIdAsync(id, ct);
        public Task CreatePendingTransferAsync(InventoryTransfer transfer, CancellationToken ct = default) => inner.CreatePendingTransferAsync(transfer, ct);
    }

    private sealed class FixedTimeProvider(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
