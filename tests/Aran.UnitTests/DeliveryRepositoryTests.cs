using System.ComponentModel.DataAnnotations;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

/// <summary>Repository tests use an isolated in-memory SQLite connection and never contact shared databases.</summary>
public sealed class DeliveryRepositoryTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly DeliveryRepository _repository;
    private readonly Guid _actor = Guid.NewGuid();

    public DeliveryRepositoryTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.Add(User(_actor));
        _db.SaveChanges();
        _repository = new DeliveryRepository(_db);
    }

    [Fact]
    public async Task Retrieval_LoadsCompleteAggregateAndFiltersByActor()
    {
        var delivery = NewDelivery(DeliveryStatus.Accepted, picked: 0);
        delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id,
            AssignedActorUserId = _actor, AssignedByUserId = _actor, ActorType = DeliveryActorType.Donor,
            Status = DeliveryAssignmentStatus.Accepted, AssignedAtUtc = At, RespondedAtUtc = At.AddMinutes(1) });
        await Seed(delivery);

        var loaded = await _repository.GetByIdAsync(delivery.Id);
        Assert.NotNull(loaded);
        Assert.Single(loaded.Items);
        Assert.Single(loaded.Assignments);
        Assert.Equal(3, loaded.StatusHistory.Count);
        Assert.Equal(delivery.Id, Assert.Single(await _repository.GetByAssignedActorAsync(_actor)).Id);
        Assert.Empty(await _repository.GetByDonationIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AssignmentSave_AdvancesStateAndRejectsSecondActiveAssignment()
    {
        var delivery = await CreateDonorDelivery();
        var assignment = Assignment(delivery.Id, DeliveryAssignmentStatus.Pending);
        var history = History(delivery.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, At.AddMinutes(1));
        await _repository.SaveAssignmentAtomicallyAsync(assignment, history, DeliveryStatus.PendingAssignment, At);

        Assert.Equal(DeliveryStatus.Assigned, (await _repository.GetByIdAsync(delivery.Id))!.Status);
        Assert.Equal(assignment.Id, (await _repository.GetActiveAssignmentAsync(delivery.Id))!.Id);
        var second = Assignment(delivery.Id, DeliveryAssignmentStatus.Pending);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.SaveAssignmentAtomicallyAsync(second,
            History(delivery.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, second.AssignedAtUtc),
            DeliveryStatus.PendingAssignment, At));
        Assert.Single(await _repository.GetAssignmentsAsync(delivery.Id));
    }

    [Fact]
    public async Task AssignmentResponse_AcceptsOnlyExpectedPendingAssignmentAndRecordsHistory()
    {
        var delivery = await CreateDonorDelivery();
        var assignment = Assignment(delivery.Id, DeliveryAssignmentStatus.Pending);
        await _repository.SaveAssignmentAtomicallyAsync(assignment,
            History(delivery.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, At.AddMinutes(1)),
            DeliveryStatus.PendingAssignment, At);
        assignment.Status = DeliveryAssignmentStatus.Accepted;
        assignment.RespondedAtUtc = At.AddMinutes(2);
        await _repository.SaveAssignmentResponseAtomicallyAsync(assignment, DeliveryAssignmentStatus.Pending, At.AddMinutes(1),
            History(delivery.Id, DeliveryStatus.Assigned, DeliveryStatus.Accepted, At.AddMinutes(2)),
            DeliveryStatus.Assigned, At.AddMinutes(1));

        Assert.Equal(DeliveryStatus.Accepted, (await _repository.GetByIdAsync(delivery.Id))!.Status);
        Assert.Equal(DeliveryAssignmentStatus.Accepted, (await _repository.GetAssignmentsAsync(delivery.Id)).Single().Status);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.SaveAssignmentResponseAtomicallyAsync(assignment,
            DeliveryAssignmentStatus.Pending, At.AddMinutes(1),
            History(delivery.Id, DeliveryStatus.Assigned, DeliveryStatus.Accepted, At.AddMinutes(2)),
            DeliveryStatus.Assigned, At.AddMinutes(1)));
    }

    [Fact]
    public async Task AssignmentResponse_RejectionReturnsDeliveryToPendingAndPreservesReason()
    {
        var delivery = await CreateDonorDelivery();
        var assignment = Assignment(delivery.Id, DeliveryAssignmentStatus.Pending);
        await _repository.SaveAssignmentAtomicallyAsync(assignment,
            History(delivery.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, At.AddMinutes(1)),
            DeliveryStatus.PendingAssignment, At);
        assignment.Status = DeliveryAssignmentStatus.Rejected;
        assignment.RespondedAtUtc = At.AddMinutes(2);
        assignment.RejectionReason = "  Cannot collect today  ";
        var history = History(delivery.Id, DeliveryStatus.Assigned, DeliveryStatus.PendingAssignment, At.AddMinutes(2));
        history.Reason = "Cannot collect today";
        await _repository.SaveAssignmentResponseAtomicallyAsync(assignment, DeliveryAssignmentStatus.Pending, At.AddMinutes(1),
            history, DeliveryStatus.Assigned, At.AddMinutes(1));

        Assert.Equal(DeliveryStatus.PendingAssignment, (await _repository.GetByIdAsync(delivery.Id))!.Status);
        Assert.Equal("Cannot collect today", (await _repository.GetAssignmentsAsync(delivery.Id)).Single().RejectionReason);
        Assert.Null(await _repository.GetActiveAssignmentAsync(delivery.Id));
    }

    [Fact]
    public async Task Pickup_UpdatesOnlyPlannedItemAndRejectsStaleWrite()
    {
        var delivery = await CreateAcceptedDonorDelivery();
        var item = delivery.Items.Single();
        var proposed = Clone(item); proposed.PickedUpQuantity = 7m;
        await _repository.SavePickupAtomicallyAsync(delivery.Id, [proposed], At.AddMinutes(3),
            History(delivery.Id, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, At.AddMinutes(3)),
            DeliveryStatus.Accepted, At.AddMinutes(2));
        Assert.Equal(7m, (await _repository.GetByIdAsync(delivery.Id))!.Items.Single().PickedUpQuantity);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.SavePickupAtomicallyAsync(delivery.Id,
            [proposed], At.AddMinutes(4), History(delivery.Id, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, At.AddMinutes(4)),
            DeliveryStatus.Accepted, At.AddMinutes(2)));
    }

    [Fact]
    public async Task StatusTransition_AllowsPickedUpToInTransitAndRejectsInvalidTransitions()
    {
        var delivery = await CreateAcceptedDonorDelivery();
        var source = delivery.Items.Single(); var picked = Clone(source); picked.PickedUpQuantity = 8m;
        await _repository.SavePickupAtomicallyAsync(delivery.Id, [picked], At.AddMinutes(3),
            History(delivery.Id, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, At.AddMinutes(3)),
            DeliveryStatus.Accepted, At.AddMinutes(2));
        await _repository.SaveStatusTransitionAtomicallyAsync(delivery.Id, DeliveryStatus.InTransit, null,
            History(delivery.Id, DeliveryStatus.PickedUp, DeliveryStatus.InTransit, At.AddMinutes(4)),
            DeliveryStatus.PickedUp, At.AddMinutes(3));
        Assert.Equal(DeliveryStatus.InTransit, (await _repository.GetByIdAsync(delivery.Id))!.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.SaveStatusTransitionAtomicallyAsync(delivery.Id,
            DeliveryStatus.Delivered, null, History(delivery.Id, DeliveryStatus.InTransit, DeliveryStatus.Delivered, At.AddMinutes(5)),
            DeliveryStatus.InTransit, At.AddMinutes(4)));
    }

    [Fact]
    public async Task Confirmation_PersistsPartialReceiptWithCanonicalReferenceAndNoInventoryMovement()
    {
        var inventoryHub = Hub();
        var inventory = new InventoryItem { Id = Guid.NewGuid(), ReliefHubId = inventoryHub.Id, Name = "Rice",
            Category = DonationCategory.Food, UnitOfMeasurement = "kg", AvailableQuantity = 4m,
            ReservedQuantity = 2m, DistributedQuantity = 1m, UpdatedAtUtc = At };
        _db.ReliefHubs.Add(inventoryHub); _db.InventoryItems.Add(inventory);
        var delivery = NewDelivery(DeliveryStatus.AwaitingConfirmation, picked: 8);
        delivery.Items.Single().InventoryItemId = inventory.Id;
        await Seed(delivery);

        var normalized = OperationReferenceNormalizer.Normalize("  DéLiVrY-Å  ");
        var confirmation = Confirmation(delivery, normalized, received: 5m, missing: 3m);
        var changedItem = Clone(delivery.Items.Single()); changedItem.ConfirmedReceivedQuantity = 5m;
        await _repository.ConfirmReceiptAtomicallyAsync(delivery.Id, [confirmation], [changedItem],
            DeliveryStatus.PartiallyDelivered, At.AddMinutes(6),
            History(delivery.Id, DeliveryStatus.AwaitingConfirmation, DeliveryStatus.PartiallyDelivered, At.AddMinutes(6)),
            DeliveryStatus.AwaitingConfirmation, At.AddMinutes(5));

        var result = (await _repository.GetByIdAsync(delivery.Id))!;
        Assert.Equal(DeliveryStatus.PartiallyDelivered, result.Status);
        Assert.Equal(At.AddMinutes(6), result.CompletedAtUtc);
        Assert.Equal(3m, Assert.Single(await _repository.GetConfirmationsAsync(delivery.Id)).MissingQuantity);
        var caseVariant = OperationReferenceNormalizer.Normalize("délivry-å");
        Assert.True(await _repository.ConfirmationOperationReferenceExistsAsync(delivery.Id, caseVariant.CanonicalKey));
        var unchangedInventory = await _db.InventoryItems.AsNoTracking().SingleAsync(x => x.Id == inventory.Id);
        Assert.Equal(4m, unchangedInventory.AvailableQuantity);
        Assert.Equal(2m, unchangedInventory.ReservedQuantity);
        Assert.Equal(1m, unchangedInventory.DistributedQuantity);
    }

    [Fact]
    public async Task Confirmation_InvalidPlanRollsBackParentStatusAndHistory()
    {
        var delivery = NewDelivery(DeliveryStatus.AwaitingConfirmation, picked: 8);
        await Seed(delivery);
        var normalized = OperationReferenceNormalizer.Normalize("rollback-ref");
        var confirmation = Confirmation(delivery, normalized, received: 5m, missing: 3m);
        var updated = Clone(delivery.Items.Single()); updated.ConfirmedReceivedQuantity = 5m;

        await Assert.ThrowsAsync<ValidationException>(() => _repository.ConfirmReceiptAtomicallyAsync(delivery.Id,
            [confirmation], [updated], DeliveryStatus.Delivered, At.AddMinutes(6),
            History(delivery.Id, DeliveryStatus.AwaitingConfirmation, DeliveryStatus.Delivered, At.AddMinutes(6)),
            DeliveryStatus.AwaitingConfirmation, At.AddMinutes(5)));
        var unchanged = (await _repository.GetByIdAsync(delivery.Id))!;
        Assert.Equal(DeliveryStatus.AwaitingConfirmation, unchanged.Status);
        Assert.Null(unchanged.CompletedAtUtc);
        Assert.Empty(await _repository.GetConfirmationsAsync(delivery.Id));
        Assert.Equal(At.AddMinutes(5), unchanged.UpdatedAtUtc);
    }

    [Fact]
    public async Task Confirmation_RejectsDifferentCanonicalKeyAlreadyPersistedForSameEvent()
    {
        var delivery = NewDelivery(DeliveryStatus.AwaitingConfirmation, picked: 8);
        await Seed(delivery);
        var normalized = OperationReferenceNormalizer.Normalize("same-event");
        var confirmation = Confirmation(delivery, normalized, 5m, 3m);
        var updated = Clone(delivery.Items.Single()); updated.ConfirmedReceivedQuantity = 5m;
        // A changed stored key is corruption; it must not be silently accepted as a valid event.
        confirmation.ConfirmationOperationReferenceKey = System.Text.Encoding.UTF8.GetBytes("wrong-key");
        await Assert.ThrowsAsync<ValidationException>(() => _repository.ConfirmReceiptAtomicallyAsync(delivery.Id,
            [confirmation], [updated], DeliveryStatus.PartiallyDelivered, At.AddMinutes(6),
            History(delivery.Id, DeliveryStatus.AwaitingConfirmation, DeliveryStatus.PartiallyDelivered, At.AddMinutes(6)),
            DeliveryStatus.AwaitingConfirmation, At.AddMinutes(5)));
        Assert.Empty(await _repository.GetConfirmationsAsync(delivery.Id));
    }

    private async Task<ReliefDelivery> CreateDonorDelivery()
    {
        var donation = new Donation { Id = Guid.NewGuid(), DonorUserId = _actor, DonorName = "Test Donor", DonorPhone = "+94770000000",
            CollectionAddress = "Test location", DeliveryMethod = DonationDeliveryMethod.SelfDelivery, Status = DonationStatus.Accepted,
            CreatedAtUtc = At.AddDays(-1), UpdatedAtUtc = At.AddDays(-1) };
        donation.Items.Add(new DonationItem { Id = Guid.NewGuid(), DonationId = donation.Id, Category = DonationCategory.Food,
            Name = "Rice", Quantity = 10m, UnitOfMeasurement = "kg" });
        donation.StatusHistory.Add(new DonationStatusHistory { Id = Guid.NewGuid(), DonationId = donation.Id,
            PreviousStatus = DonationStatus.Pending, NewStatus = DonationStatus.Accepted, ActorUserId = _actor,
            TimestampUtc = At.AddDays(-1) });
        var hub = Hub();
        _db.Donations.Add(donation); _db.ReliefHubs.Add(hub); await _db.SaveChangesAsync();
        var delivery = NewDelivery(DeliveryStatus.PendingAssignment, picked: 0);
        delivery.DonationId = donation.Id; delivery.DestinationReliefHubId = hub.Id;
        var source = donation.Items.Single();
        var item = delivery.Items.Single(); item.DonationItemId = source.Id;
        await _repository.CreateAsync(delivery);
        _db.ChangeTracker.Clear();
        return delivery;
    }

    private async Task<ReliefDelivery> CreateAcceptedDonorDelivery()
    {
        var delivery = await CreateDonorDelivery();
        var assignment = Assignment(delivery.Id, DeliveryAssignmentStatus.Pending);
        await _repository.SaveAssignmentAtomicallyAsync(assignment,
            History(delivery.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, At.AddMinutes(1)),
            DeliveryStatus.PendingAssignment, At);
        assignment.Status = DeliveryAssignmentStatus.Accepted;
        assignment.RespondedAtUtc = At.AddMinutes(2);
        await _repository.SaveAssignmentResponseAtomicallyAsync(assignment, DeliveryAssignmentStatus.Pending, At.AddMinutes(1),
            History(delivery.Id, DeliveryStatus.Assigned, DeliveryStatus.Accepted, At.AddMinutes(2)),
            DeliveryStatus.Assigned, At.AddMinutes(1));
        return (await _repository.GetByIdAsync(delivery.Id))!;
    }

    private ReliefDelivery NewDelivery(DeliveryStatus status, decimal picked)
    {
        var id = Guid.NewGuid();
        var delivery = new ReliefDelivery { Id = id, RouteType = DeliveryRouteType.DonorToHub,
            Status = status, CreatedByActorUserId = _actor, CreatedAtUtc = At, UpdatedAtUtc = At.AddMinutes((int)status) };
        delivery.Items.Add(new DeliveryItem { Id = Guid.NewGuid(), DeliveryId = id, Name = "Rice", Category = DonationCategory.Food,
            UnitOfMeasurement = "kg", PlannedQuantity = 10m, PickedUpQuantity = picked,
            ConfirmedReceivedQuantity = 0m });
        var statuses = StatusChain(status);
        for (var i = 0; i < statuses.Count; i++) delivery.StatusHistory.Add(new DeliveryStatusHistory {
            Id = Guid.NewGuid(), DeliveryId = id, PreviousStatus = i == 0 ? null : statuses[i - 1], NewStatus = statuses[i],
            ActorUserId = _actor, TimestampUtc = At.AddMinutes(i) });
        if (status is DeliveryStatus.PickedUp or DeliveryStatus.InTransit or DeliveryStatus.AwaitingConfirmation)
            delivery.PickedUpAtUtc = At.AddMinutes(3);
        if (status is DeliveryStatus.Delivered or DeliveryStatus.PartiallyDelivered) delivery.CompletedAtUtc = At.AddMinutes(5);
        return delivery;
    }

    private static List<DeliveryStatus> StatusChain(DeliveryStatus status) => status switch
    {
        DeliveryStatus.PendingAssignment => [DeliveryStatus.PendingAssignment],
        DeliveryStatus.Assigned => [DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned],
        DeliveryStatus.Accepted => [DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, DeliveryStatus.Accepted],
        DeliveryStatus.PickedUp => [DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, DeliveryStatus.Accepted, DeliveryStatus.PickedUp],
        DeliveryStatus.InTransit => [DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, DeliveryStatus.InTransit],
        DeliveryStatus.AwaitingConfirmation => [DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, DeliveryStatus.InTransit, DeliveryStatus.AwaitingConfirmation],
        _ => [DeliveryStatus.PendingAssignment]
    };

    private DeliveryAssignment Assignment(Guid deliveryId, DeliveryAssignmentStatus status) => new()
    { Id = Guid.NewGuid(), DeliveryId = deliveryId, AssignedActorUserId = _actor, AssignedByUserId = _actor,
        ActorType = DeliveryActorType.Donor, Status = status, AssignedAtUtc = At.AddMinutes(1) };

    private DeliveryStatusHistory History(Guid deliveryId, DeliveryStatus previous, DeliveryStatus next, DateTime at) => new()
    { Id = Guid.NewGuid(), DeliveryId = deliveryId, PreviousStatus = previous, NewStatus = next, ActorUserId = _actor, TimestampUtc = at };

    private DeliveryConfirmation Confirmation(ReliefDelivery d, NormalizedOperationReference operation, decimal received, decimal missing) => new()
    { Id = Guid.NewGuid(), DeliveryId = d.Id, DeliveryItemId = d.Items.Single().Id, ConfirmedReceivedQuantity = received,
        MissingQuantity = missing, ConfirmingActorUserId = _actor, ConfirmationOperationReference = operation.Value,
        ConfirmationOperationReferenceKey = operation.CanonicalKey.ToArray(), ConfirmedAtUtc = At.AddMinutes(6) };

    private static DeliveryItem Clone(DeliveryItem x) => new() { Id = x.Id, DeliveryId = x.DeliveryId, DonationItemId = x.DonationItemId,
        InventoryItemId = x.InventoryItemId, InventoryAllocationId = x.InventoryAllocationId, Name = x.Name, Category = x.Category,
        UnitOfMeasurement = x.UnitOfMeasurement, PlannedQuantity = x.PlannedQuantity, PickedUpQuantity = x.PickedUpQuantity,
        ConfirmedReceivedQuantity = x.ConfirmedReceivedQuantity };

    private async Task Seed(ReliefDelivery delivery)
    {
        _db.ReliefDeliveries.Add(delivery);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private ReliefHub Hub() => new() { Id = Guid.NewGuid(), Name = "Test Hub", Address = "Private address",
        District = "Colombo", IsActive = true, CreatedAtUtc = At, UpdatedAtUtc = At };

    private static User User(Guid id) => new() { UserId = id, LoginIdentifier = $"{id:N}@test.local",
        NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL", AccountStatus = "active",
        CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) };

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

}
