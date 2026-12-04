using Aran.Api.Common;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

public sealed class InventoryRepositoryTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly InventoryRepository _repository;
    private readonly Guid _actorId = Guid.NewGuid();

    public InventoryRepositoryTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands)
            .Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.Add(User(_actorId));
        _db.SaveChanges();
        _repository = new InventoryRepository(_db, new FixedTimeProvider(At.AddDays(1)));
    }

    [Fact]
    public async Task HubOperations_CreateListGetUpdateAndRejectStaleReplacement()
    {
        var hub = Hub("Primary");
        await _repository.CreateHubAsync(hub);
        var inactive = Hub("Inactive");
        inactive.IsActive = false;
        await _repository.CreateHubAsync(inactive);

        Assert.Equal(2, (await _repository.ListHubsAsync()).Count);
        Assert.Single(await _repository.ListHubsAsync(true));
        Assert.Equal(hub.Id, (await _repository.GetHubByIdAsync(hub.Id))!.Id);

        var current = (await _repository.GetHubByIdAsync(hub.Id))!;
        var stale = (await _repository.GetHubByIdAsync(hub.Id))!;
        current.Name = "Updated Primary";
        current.UpdatedAtUtc = At.AddHours(1);
        await _repository.UpdateHubAsync(current, true, At);
        Assert.Equal("Updated Primary", (await _repository.GetHubByIdAsync(hub.Id))!.Name);

        stale.Name = "Stale overwriter";
        stale.UpdatedAtUtc = At.AddHours(2);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.UpdateHubAsync(stale, true, At));
        Assert.Equal("Updated Primary", (await _repository.GetHubByIdAsync(hub.Id))!.Name);
    }

    [Fact]
    public async Task InventoryQueries_FindMatchingItemsAndReturnTransactionsInChronologicalOrder()
    {
        var hub = Hub("Queries");
        var first = Item(hub.Id, "Rice", 10m);
        var second = Item(hub.Id, "Beans", 2m);
        await _db.ReliefHubs.AddAsync(hub);
        await _db.InventoryItems.AddRangeAsync(first, second);
        _db.InventoryTransactions.Add(Transaction(first, InventoryTransactionType.Adjustment, 1m,
            10m, 0m, 0m, 11m, 0m, 0m, "Q-1", At));
        _db.InventoryTransactions.Add(Transaction(first, InventoryTransactionType.Adjustment, 1m,
            11m, 0m, 0m, 12m, 0m, 0m, "Q-2", At.AddMinutes(1)));
        await _db.SaveChangesAsync();

        Assert.Equal(first.Id, (await _repository.GetInventoryItemByIdAsync(first.Id))!.Id);
        Assert.Equal(2, (await _repository.GetInventoryItemsByHubIdAsync(hub.Id)).Count);
        Assert.Single(await _repository.FindMatchingInventoryItemsAsync(hub.Id, DonationCategory.Food, " rice ", "KG"));
        var history = await _repository.GetTransactionsByInventoryItemIdAsync(first.Id);
        Assert.Equal(2, history.Count);
        Assert.Equal("Q-1", history[0].RelatedOperationReference);
        Assert.Empty(await _repository.GetTransactionsByInventoryItemIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ReceiptOperations_RecordAcrossHubsPreventCanonicalDuplicatesAndSetDonationStatus()
    {
        var donation = DonationWithItem(10m, DonationStatus.Accepted);
        var firstHub = Hub("Receipt A");
        var secondHub = Hub("Receipt B");
        var firstItem = Item(firstHub.Id, "Rice", 5m);
        var secondItem = Item(secondHub.Id, "Rice", 1m);
        await SeedDonationAndInventory(donation, firstHub, secondHub, firstItem, secondItem);

        var firstPlan = ReceiptPlan(donation, firstHub, firstItem, 7m, "  recpt-Alpha ", 5m);
        await SaveReceipt(firstPlan, 5m, 0m, 10m, 0m);
        Assert.True(await _repository.ReceiptOperationReferenceExistsAsync(
            OperationReferenceNormalizer.Normalize("RECPT-alpha").CanonicalKey));
        var partlyReceived = (await new DonationRepository(_db).GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.PartiallyReceived, partlyReceived.Status);
        Assert.Equal(3, partlyReceived.StatusHistory.Count);
        Assert.Equal(12m, (await _repository.GetInventoryItemByIdAsync(firstItem.Id))!.AvailableQuantity);
        Assert.Single(await _repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id));

        var duplicate = ReceiptPlan(donation, secondHub, secondItem, 1m, "RECPT-ALPHA", 1m);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveReceipt(duplicate, 1m, 0m, 10m, 7m));
        Assert.Equal(1m, (await _repository.GetInventoryItemByIdAsync(secondItem.Id))!.AvailableQuantity);

        var last = ReceiptPlan(donation, secondHub, secondItem, 3m, "RECPT-Beta", 1m);
        await SaveReceipt(last, 1m, 0m, 10m, 7m);
        var completed = (await new DonationRepository(_db).GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.Received, completed.Status);
        Assert.Equal(4, completed.StatusHistory.Count);
        Assert.Equal(16m, (await _repository.GetInventoryItemByIdAsync(firstItem.Id))!.AvailableQuantity
            + (await _repository.GetInventoryItemByIdAsync(secondItem.Id))!.AvailableQuantity);
        Assert.Equal(2, (await _repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id)).Count);
    }

    [Fact]
    public async Task ReceiptOperation_RejectsCumulativeOverReceiptWithoutChangingStockOrHistory()
    {
        var donation = DonationWithItem(4m, DonationStatus.Accepted);
        var firstHub = Hub("Cumulative A");
        var secondHub = Hub("Cumulative B");
        var firstItem = Item(firstHub.Id, "Rice", 0m);
        var secondItem = Item(secondHub.Id, "Rice", 0m);
        await SeedDonationAndInventory(donation, firstHub, secondHub, firstItem, secondItem);
        await SaveReceipt(ReceiptPlan(donation, firstHub, firstItem, 3m, "CUM-1", 0m), 0m, 0m, 4m, 0m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveReceipt(
            ReceiptPlan(donation, secondHub, secondItem, 2m, "CUM-2", 0m), 0m, 0m, 4m, 3m));
        Assert.Equal(0m, (await _repository.GetInventoryItemByIdAsync(secondItem.Id))!.AvailableQuantity);
        Assert.Single(await _repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id));
        Assert.Equal(DonationStatus.PartiallyReceived, (await new DonationRepository(_db).GetByIdAsync(donation.Id))!.Status);
    }

    [Fact]
    public async Task ReceiptOperation_RollsBackStockAndDonationStatusWhenLedgerInsertFails()
    {
        var donation = DonationWithItem(8m, DonationStatus.Accepted);
        var hub = Hub("Rollback");
        var item = Item(hub.Id, "Rice", 6m);
        await SeedDonationAndInventory(donation, hub, item);
        var duplicateTransactionId = Guid.NewGuid();
        _db.InventoryTransactions.Add(Transaction(item, InventoryTransactionType.Adjustment, 1m,
            6m, 0m, 0m, 7m, 0m, 0m, "existing-ledger", At, duplicateTransactionId));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var plan = ReceiptPlan(donation, hub, item, 2m, "rollback-reference", 6m);
        plan.Transaction.Id = duplicateTransactionId;
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveReceipt(plan, 6m, 0m, 8m, 0m));

        Assert.Equal(6m, (await _repository.GetInventoryItemByIdAsync(item.Id))!.AvailableQuantity);
        var unchanged = (await new DonationRepository(_db).GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.Accepted, unchanged.Status);
        Assert.Equal(2, unchanged.StatusHistory.Count);
        Assert.Empty(await _repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id));
    }

    [Fact]
    public async Task FirstReceipt_RollsBackNewInventoryItemAndDonationHistoryWhenLedgerInsertFails()
    {
        var donation = DonationWithItem(8m, DonationStatus.Accepted);
        var receivingHub = Hub("First receipt rollback");
        var existingHub = Hub("Existing ledger hub");
        var existingItem = Item(existingHub.Id, "Beans", 4m);
        _db.ReliefHubs.Add(receivingHub);
        await SeedDonationAndInventory(donation, existingHub, existingItem);
        var duplicateTransactionId = Guid.NewGuid();
        _db.InventoryTransactions.Add(Transaction(existingItem, InventoryTransactionType.Adjustment, 1m,
            4m, 0m, 0m, 5m, 0m, 0m, "existing-ledger", At, duplicateTransactionId));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var candidate = Item(receivingHub.Id, "Rice", 0m);
        var plan = ReceiptPlan(donation, receivingHub, candidate, 3m, "first-rollback", 0m);
        plan.Transaction.Id = duplicateTransactionId;
        await Assert.ThrowsAsync<DbUpdateException>(() => _repository.RecordPhysicalReceiptAtomicallyAsync(
            plan.Receipt, plan.Transaction, 0m, 0m, 0m, 8m, 0m, default, candidate));

        Assert.Empty(await _repository.GetInventoryItemsByHubIdAsync(receivingHub.Id));
        Assert.Empty(await _repository.GetReceiptsByDonationItemAsync(donation.Id, donation.Items.Single().Id));
        var unchangedDonation = (await new DonationRepository(_db).GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.Accepted, unchangedDonation.Status);
        Assert.Equal(2, unchangedDonation.StatusHistory.Count);
    }

    [Fact]
    public async Task Allocation_RequiresApprovedRequestPreservesStockAndRejectsOverallocationAndStaleBalances()
    {
        var firstHub = Hub("Allocate A");
        var secondHub = Hub("Allocate B");
        var firstItem = Item(firstHub.Id, "Rice", 10m);
        var secondItem = Item(secondHub.Id, "Rice", 10m);
        var request = ReliefRequest(ReliefRequestStatus.Approved, 5m);
        await SeedAllocation(firstHub, secondHub, firstItem, secondItem, request);

        var allocation = Allocation(firstItem, request.Id, 3m);
        await _repository.CreateAllocationAtomicallyAsync(allocation, AllocationTransaction(firstItem, allocation, 10m, 0m, "ALLOC-A"), 10m, 0m, 0m);
        var changed = (await _repository.GetInventoryItemByIdAsync(firstItem.Id))!;
        Assert.Equal(7m, changed.AvailableQuantity);
        Assert.Equal(3m, changed.ReservedQuantity);
        Assert.Equal(0m, changed.DistributedQuantity);
        Assert.Equal(allocation.Id, (await _repository.GetAllocationByIdAsync(allocation.Id))!.Id);
        Assert.Single(await _repository.GetAllocationsByInventoryItemIdAsync(firstItem.Id));
        Assert.Single(await _repository.GetAllocationsByReliefRequestIdAsync(request.Id));
        Assert.Single(await _repository.GetTransactionsByInventoryItemIdAsync(firstItem.Id));

        var over = Allocation(secondItem, request.Id, 3m);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.CreateAllocationAtomicallyAsync(
            over, AllocationTransaction(secondItem, over, 10m, 0m, "ALLOC-B"), 10m, 0m, 0m));
        Assert.Equal(10m, (await _repository.GetInventoryItemByIdAsync(secondItem.Id))!.AvailableQuantity);

        var stale = Allocation(firstItem, request.Id, 1m);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.CreateAllocationAtomicallyAsync(
            stale, AllocationTransaction(firstItem, stale, 10m, 0m, "ALLOC-STALE"), 10m, 0m, 0m));
        Assert.Single(await _repository.GetAllocationsByReliefRequestIdAsync(request.Id));
    }

    [Fact]
    public async Task Allocation_RejectsUnapprovedRequestAndPendingTransferDoesNotChangeStock()
    {
        var source = Hub("Transfer source");
        var destination = Hub("Transfer destination");
        var item = Item(source.Id, "Rice", 8m);
        var request = ReliefRequest(ReliefRequestStatus.Submitted, 5m);
        await SeedAllocation(source, destination, item, request);

        var allocation = Allocation(item, request.Id, 1m);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.CreateAllocationAtomicallyAsync(
            allocation, AllocationTransaction(item, allocation, 8m, 0m, "NOT-APPROVED"), 8m, 0m, 0m));

        var transfer = new InventoryTransfer
        {
            Id = Guid.NewGuid(), SourceReliefHubId = source.Id, DestinationReliefHubId = destination.Id,
            SourceInventoryItemId = item.Id, TransferQuantity = 4m, Status = InventoryTransferStatus.Pending,
            InitiatingActorUserId = _actorId, CreatedAtUtc = At, UpdatedAtUtc = At
        };
        await _repository.CreatePendingTransferAsync(transfer);
        Assert.Equal(transfer.Id, (await _repository.GetTransferByIdAsync(transfer.Id))!.Id);
        Assert.Single(await _repository.GetTransfersByHubIdAsync(source.Id));
        Assert.Single(await _repository.GetTransfersByHubIdAsync(destination.Id));
        var after = (await _repository.GetInventoryItemByIdAsync(item.Id))!;
        Assert.Equal(8m, after.AvailableQuantity);
        Assert.Equal(0m, after.ReservedQuantity);
    }

    private async Task SaveReceipt(ReceiptTestPlan plan, decimal available, decimal reserved, decimal donated, decimal prior) =>
        await _repository.RecordPhysicalReceiptAtomicallyAsync(plan.Receipt, plan.Transaction,
            available, reserved, 0m, donated, prior);

    private ReceiptTestPlan ReceiptPlan(Donation donation, ReliefHub hub, InventoryItem item,
        decimal quantity, string operationReference, decimal available)
    {
        var normalized = OperationReferenceNormalizer.Normalize(operationReference);
        var timestamp = At.AddHours(1);
        var receipt = new InventoryReceipt
        {
            Id = Guid.NewGuid(), ReliefHubId = hub.Id, InventoryItemId = item.Id,
            DonationId = donation.Id, DonationItemId = donation.Items.Single().Id,
            ReceivedQuantity = quantity, ReceivingActorUserId = _actorId,
            ReceiptOperationReference = normalized.Value,
            ReceiptOperationReferenceKey = normalized.CanonicalKey.ToArray(), ReceivedAtUtc = timestamp
        };
        var transaction = Transaction(item, InventoryTransactionType.Receipt, quantity, available, 0m, 0m,
            available + quantity, 0m, 0m, operationReference, timestamp);
        return new(receipt, transaction);
    }

    private InventoryTransaction AllocationTransaction(InventoryItem item, InventoryAllocation allocation,
        decimal available, decimal reserved, string reference) =>
        Transaction(item, InventoryTransactionType.Allocation, allocation.AllocatedQuantity,
            available, reserved, 0m, available - allocation.AllocatedQuantity,
            reserved + allocation.AllocatedQuantity, 0m, reference, At);

    private InventoryTransaction Transaction(InventoryItem item, InventoryTransactionType type, decimal quantity,
        decimal availableBefore, decimal reservedBefore, decimal distributedBefore,
        decimal availableAfter, decimal reservedAfter, decimal distributedAfter, string reference,
        DateTime timestamp, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), InventoryItemId = item.Id, Type = type, Quantity = quantity,
        AvailableQuantityBefore = availableBefore, ReservedQuantityBefore = reservedBefore,
        DistributedQuantityBefore = distributedBefore, AvailableQuantityAfter = availableAfter,
        ReservedQuantityAfter = reservedAfter, DistributedQuantityAfter = distributedAfter,
        RelatedOperationReference = reference, ActorUserId = _actorId, TimestampUtc = timestamp
    };

    private InventoryAllocation Allocation(InventoryItem item, Guid requestId, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), InventoryItemId = item.Id, ReliefRequestId = requestId,
        AllocatedQuantity = quantity, Status = InventoryAllocationStatus.Allocated,
        AllocatingActorUserId = _actorId, CreatedAtUtc = At, UpdatedAtUtc = At
    };

    private static Donation DonationWithItem(decimal quantity, DonationStatus status)
    {
        var donorId = Guid.NewGuid();
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = donorId, DonorName = "Synthetic donor",
            DonorPhone = "+94770000000", CollectionAddress = "Synthetic address",
            DeliveryMethod = DonationDeliveryMethod.SelfDelivery, Status = status,
            CreatedAtUtc = At, UpdatedAtUtc = At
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
        if (status != DonationStatus.Pending)
            donation.StatusHistory.Add(new DonationStatusHistory
            {
                Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = DonationStatus.Pending,
                NewStatus = status, ActorUserId = donorId, TimestampUtc = At.AddMinutes(1)
            });
        return donation;
    }

    private static ReliefHub Hub(string name) => new()
    {
        Id = Guid.NewGuid(), Name = name, Address = "Synthetic address", District = "Colombo",
        IsActive = true, CreatedAtUtc = At, UpdatedAtUtc = At
    };

    private static InventoryItem Item(Guid hubId, string name, decimal available) => new()
    {
        Id = Guid.NewGuid(), ReliefHubId = hubId, Name = name, Category = DonationCategory.Food,
        UnitOfMeasurement = "kg", AvailableQuantity = available, ReservedQuantity = 0m,
        DistributedQuantity = 0m, UpdatedAtUtc = At
    };

    private static ReliefRequest ReliefRequest(ReliefRequestStatus status, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), OwnerId = Guid.NewGuid().ToString(), AffectedPersonCount = 1,
        LocationDescription = "Synthetic location", Status = status,
        Items = [new ReliefRequestItem { Id = Guid.NewGuid(), Category = "Food", ItemName = "Rice", Unit = "kg", Quantity = quantity }]
    };

    private async Task SeedDonationAndInventory(Donation donation, ReliefHub firstHub, params InventoryItem[] items)
    {
        _db.Users.Add(User(donation.DonorUserId));
        await _db.Donations.AddAsync(donation);
        await _db.ReliefHubs.AddAsync(firstHub);
        await _db.InventoryItems.AddRangeAsync(items);
        await _db.SaveChangesAsync();
    }

    private async Task SeedDonationAndInventory(Donation donation, ReliefHub firstHub, ReliefHub secondHub,
        InventoryItem firstItem, InventoryItem secondItem)
    {
        _db.Users.Add(User(donation.DonorUserId));
        await _db.Donations.AddAsync(donation);
        await _db.ReliefHubs.AddRangeAsync(firstHub, secondHub);
        await _db.InventoryItems.AddRangeAsync(firstItem, secondItem);
        await _db.SaveChangesAsync();
    }

    private async Task SeedAllocation(ReliefHub firstHub, ReliefHub secondHub, InventoryItem firstItem,
        InventoryItem secondItem, ReliefRequest request)
    {
        await _db.ReliefHubs.AddRangeAsync(firstHub, secondHub);
        await _db.InventoryItems.AddRangeAsync(firstItem, secondItem);
        await _db.ReliefRequests.AddAsync(request);
        await _db.SaveChangesAsync();
    }

    private async Task SeedAllocation(ReliefHub firstHub, ReliefHub secondHub, InventoryItem item, ReliefRequest request)
    {
        await _db.ReliefHubs.AddRangeAsync(firstHub, secondHub);
        await _db.InventoryItems.AddAsync(item);
        await _db.ReliefRequests.AddAsync(request);
        await _db.SaveChangesAsync();
    }

    private static User User(Guid id) => new()
    {
        UserId = id, LoginIdentifier = $"{id:N}@test.local", NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL",
        AccountStatus = "active", CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At)
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed record ReceiptTestPlan(InventoryReceipt Receipt, InventoryTransaction Transaction);

    private sealed class FixedTimeProvider(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
