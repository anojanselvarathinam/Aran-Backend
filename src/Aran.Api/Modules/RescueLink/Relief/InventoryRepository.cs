using System.ComponentModel.DataAnnotations;
using System.Data;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// EF Core persistence for RescueLink hubs and inventory. Stock writes revalidate persisted
/// state inside a transaction, use conditional balance updates, and append immutable ledgers.
/// </summary>
public sealed class InventoryRepository(AranDbContext db, TimeProvider? clock = null) : IInventoryRepository
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<ReliefHub?> GetHubByIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        RequireId(hubId, nameof(hubId));
        var hub = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == hubId, cancellationToken);
        if (hub is not null) NormalizeHub(hub);
        return hub;
    }

    public async Task<IReadOnlyList<ReliefHub>> ListHubsAsync(bool? isActive = null, CancellationToken cancellationToken = default)
    {
        var query = db.ReliefHubs.AsNoTracking();
        if (isActive.HasValue) query = query.Where(x => x.IsActive == isActive.Value);
        var hubs = await query.OrderBy(x => x.District).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        foreach (var hub in hubs) NormalizeHub(hub);
        return hubs;
    }

    public async Task CreateHubAsync(ReliefHub hub, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hub);
        RequireId(hub.Id, nameof(hub.Id));
        ValidateHubFields(hub);
        hub.CreatedAtUtc = TruncateTimestamp(RequireUtc(hub.CreatedAtUtc, nameof(hub.CreatedAtUtc)));
        hub.UpdatedAtUtc = TruncateTimestamp(RequireUtc(hub.UpdatedAtUtc, nameof(hub.UpdatedAtUtc)));
        if (hub.UpdatedAtUtc < hub.CreatedAtUtc)
            throw new ValidationException("Hub update time cannot precede creation time.");

        db.ReliefHubs.Add(hub);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateHubAsync(ReliefHub hub, bool expectedIsActive, DateTime expectedUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hub);
        RequireId(hub.Id, nameof(hub.Id));
        ValidateHubFields(hub);
        ValidateStoredUtc(expectedUpdatedAtUtc, nameof(expectedUpdatedAtUtc));
        var proposedCreatedAt = RequireUtc(hub.CreatedAtUtc, nameof(hub.CreatedAtUtc));
        var proposedUpdatedAt = TruncateTimestamp(RequireUtc(hub.UpdatedAtUtc, nameof(hub.UpdatedAtUtc)));

        var current = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == hub.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Relief hub was not found.");
        NormalizeHub(current);
        if (current.IsActive != expectedIsActive || current.UpdatedAtUtc != expectedUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("Relief hub changed after it was read.");
        if (current.CreatedAtUtc != proposedCreatedAt)
            throw new ValidationException("Hub creation time is immutable.");
        if (proposedUpdatedAt <= expectedUpdatedAtUtc)
            proposedUpdatedAt = NextTimestamp(expectedUpdatedAtUtc);
        if (proposedUpdatedAt < current.CreatedAtUtc)
            throw new ValidationException("Hub update time cannot precede creation time.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var affected = await db.ReliefHubs.Where(x => x.Id == hub.Id && x.IsActive == expectedIsActive
                && x.UpdatedAtUtc == expectedUpdatedAtUtc)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Name, hub.Name)
                .SetProperty(x => x.Address, hub.Address)
                .SetProperty(x => x.District, hub.District)
                .SetProperty(x => x.Latitude, hub.Latitude)
                .SetProperty(x => x.Longitude, hub.Longitude)
                .SetProperty(x => x.ContactName, hub.ContactName)
                .SetProperty(x => x.ContactPhone, hub.ContactPhone)
                .SetProperty(x => x.ContactEmail, hub.ContactEmail)
                .SetProperty(x => x.IsActive, hub.IsActive)
                .SetProperty(x => x.UpdatedAtUtc, proposedUpdatedAt), cancellationToken);
        if (affected != 1) throw new DbUpdateConcurrencyException("Relief hub changed while it was being updated.");

        SynchronizeTrackedHub(hub, proposedUpdatedAt);
        hub.UpdatedAtUtc = proposedUpdatedAt;
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<InventoryItem?> GetInventoryItemByIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default)
    {
        RequireId(inventoryItemId, nameof(inventoryItemId));
        var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == inventoryItemId, cancellationToken);
        if (item is not null) item.UpdatedAtUtc = ReadUtc(item.UpdatedAtUtc);
        return item;
    }

    public async Task<IReadOnlyList<InventoryItem>> GetInventoryItemsByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        RequireId(hubId, nameof(hubId));
        var items = await db.InventoryItems.AsNoTracking().Where(x => x.ReliefHubId == hubId)
            .OrderBy(x => x.Category).ThenBy(x => x.Name).ThenBy(x => x.UnitOfMeasurement).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        foreach (var item in items) item.UpdatedAtUtc = ReadUtc(item.UpdatedAtUtc);
        return items;
    }

    public async Task<IReadOnlyList<InventoryItem>> FindMatchingInventoryItemsAsync(Guid hubId, DonationCategory category,
        string name, string unitOfMeasurement, CancellationToken cancellationToken = default)
    {
        RequireId(hubId, nameof(hubId));
        if (!Enum.IsDefined(category)) throw new ArgumentOutOfRangeException(nameof(category));
        RequireText(name, nameof(name));
        RequireText(unitOfMeasurement, nameof(unitOfMeasurement));

        // Keep hub/category filtering in SQL; perform the service's Trim + OrdinalIgnoreCase
        // comparison in .NET so behavior does not depend on the configured database collation.
        var candidates = await db.InventoryItems.AsNoTracking()
            .Where(x => x.ReliefHubId == hubId && x.Category == category)
            .ToListAsync(cancellationToken);
        return candidates.Where(x => SameText(x.Name, name) && SameText(x.UnitOfMeasurement, unitOfMeasurement))
            .OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.UnitOfMeasurement, StringComparer.Ordinal)
            .ThenBy(x => x.Id).Select(item => { item.UpdatedAtUtc = ReadUtc(item.UpdatedAtUtc); return item; }).ToArray();
    }

    public async Task<IReadOnlyList<InventoryTransaction>> GetTransactionsByInventoryItemIdAsync(Guid inventoryItemId,
        CancellationToken cancellationToken = default)
    {
        RequireId(inventoryItemId, nameof(inventoryItemId));
        var records = await db.InventoryTransactions.AsNoTracking().Where(x => x.InventoryItemId == inventoryItemId)
            .OrderBy(x => x.TimestampUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var record in records) record.TimestampUtc = ReadUtc(record.TimestampUtc);
        return records;
    }

    public async Task<bool> ReceiptOperationReferenceExistsAsync(ReadOnlyMemory<byte> canonicalOperationReferenceKey,
        CancellationToken cancellationToken = default)
    {
        if (canonicalOperationReferenceKey.IsEmpty)
            throw new ValidationException("A canonical operation reference key is required.");
        var key = canonicalOperationReferenceKey.ToArray();
        return await db.InventoryReceipts.AsNoTracking()
            .AnyAsync(x => x.ReceiptOperationReferenceKey == key, cancellationToken);
    }

    public async Task<IReadOnlyList<InventoryReceipt>> GetReceiptsByDonationItemAsync(Guid donationId, Guid donationItemId,
        CancellationToken cancellationToken = default)
    {
        RequireId(donationId, nameof(donationId));
        RequireId(donationItemId, nameof(donationItemId));
        var receipts = await db.InventoryReceipts.AsNoTracking()
            .Where(x => x.DonationId == donationId && x.DonationItemId == donationItemId)
            .OrderBy(x => x.ReceivedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var receipt in receipts) receipt.ReceivedAtUtc = ReadUtc(receipt.ReceivedAtUtc);
        return receipts;
    }

    public async Task RecordPhysicalReceiptAtomicallyAsync(InventoryReceipt receipt, InventoryTransaction transaction,
        decimal expectedAvailableQuantity, decimal expectedReservedQuantity, decimal expectedDistributedQuantity,
        decimal originalDonatedQuantity, decimal expectedPreviouslyReceivedQuantity,
        CancellationToken cancellationToken = default, InventoryItem? inventoryItemToCreate = null)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateReceiptEnvelope(receipt, transaction, expectedAvailableQuantity, expectedReservedQuantity,
            expectedDistributedQuantity, originalDonatedQuantity, expectedPreviouslyReceivedQuantity);
        receipt.ReceivedAtUtc = TruncateTimestamp(RequireUtc(receipt.ReceivedAtUtc, nameof(receipt.ReceivedAtUtc)));
        transaction.TimestampUtc = TruncateTimestamp(RequireUtc(transaction.TimestampUtc, nameof(transaction.TimestampUtc)));
        if (receipt.ReceivedAtUtc != transaction.TimestampUtc)
            throw new ValidationException("Receipt and transaction timestamps must match.");

        var reference = OperationReferenceNormalizer.Normalize(receipt.ReceiptOperationReference);
        var transactionReference = OperationReferenceNormalizer.Normalize(transaction.RelatedOperationReference);
        if (!OperationReferenceNormalizer.KeysEqual(reference.CanonicalKey, transactionReference.CanonicalKey))
            throw new ValidationException("Receipt and transaction operation references must match.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        DonationStatusHistory? appendedDonationHistory = null;
        InventoryItem? appendedInventoryItem = null;
        try
        {
            if (await db.InventoryReceipts.AsNoTracking().AnyAsync(
                    x => x.ReceiptOperationReferenceKey == reference.CanonicalKey, cancellationToken))
                throw new InvalidOperationException("Receipt operation reference has already been used.");

            var donation = await db.Donations.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == receipt.DonationId, cancellationToken)
                ?? throw new KeyNotFoundException("Donation was not found.");
            donation.UpdatedAtUtc = ReadUtc(donation.UpdatedAtUtc);
            if (donation.Status is not DonationStatus.Accepted and not DonationStatus.AwaitingReceipt and not DonationStatus.PartiallyReceived)
                throw new InvalidOperationException("Donation status no longer permits physical receipt.");

            var donationItem = await db.DonationItems.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == receipt.DonationItemId && x.DonationId == donation.Id, cancellationToken)
                ?? throw new ValidationException("Donation item does not belong to the specified donation.");
            if (donationItem.Quantity <= 0 || donationItem.Quantity != originalDonatedQuantity)
                throw new DbUpdateConcurrencyException("The original donated quantity changed or is invalid.");

            var statusHistory = await db.DonationStatusHistory.AsNoTracking()
                .Where(x => x.DonationId == donation.Id).OrderByDescending(x => x.TimestampUtc).ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (statusHistory is null || statusHistory.NewStatus != donation.Status)
                throw new InvalidOperationException("Donation status history does not match its current status.");

            var hub = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == receipt.ReliefHubId, cancellationToken)
                ?? throw new KeyNotFoundException("Receiving hub was not found.");
            if (!hub.IsActive) throw new InvalidOperationException("Cannot receive stock at an inactive hub.");

            if (receipt.ReliefHubId != hub.Id)
                throw new ValidationException("Receipt must reference the specified receiving hub.");

            // This indexed hub/category range read is inside the serializable transaction. Two
            // concurrent first receipts for the same matching key cannot both commit inserts under
            // PostgreSQL SSI; one will receive a serialization conflict and can safely retry.
            var hubCategoryItems = await db.InventoryItems.AsNoTracking()
                .Where(x => x.ReliefHubId == hub.Id && x.Category == donationItem.Category)
                .ToListAsync(cancellationToken);
            var matchingItems = hubCategoryItems.Where(x => SameText(x.Name, donationItem.Name)
                && SameText(x.UnitOfMeasurement, donationItem.UnitOfMeasurement)).ToList();
            if (matchingItems.Count > 1)
                throw new InvalidOperationException("Multiple inventory items match this donation item at the receiving hub.");

            InventoryItem item;
            var createInventoryItem = matchingItems.Count == 0;
            if (createInventoryItem)
            {
                item = inventoryItemToCreate
                    ?? throw new DbUpdateConcurrencyException("The receiving hub inventory catalog changed; resolve the item and retry.");
                RequireId(item.Id, nameof(inventoryItemToCreate));
                if (item.Id != receipt.InventoryItemId || item.ReliefHubId != hub.Id
                    || item.Category != donationItem.Category || !SameText(item.Name, donationItem.Name)
                    || !SameText(item.UnitOfMeasurement, donationItem.UnitOfMeasurement))
                    throw new ValidationException("New inventory item must match the persisted donation item and receiving hub.");
                RequireLength(item.Name, 120, nameof(item.Name));
                RequireLength(item.UnitOfMeasurement, 40, nameof(item.UnitOfMeasurement));
                ValidateBalances(item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity);
                if (item.AvailableQuantity != 0 || item.ReservedQuantity != 0 || item.DistributedQuantity != 0)
                    throw new ValidationException("A new inventory item must begin with zero stock before physical receipt.");
                ValidateUtcAligned(item.UpdatedAtUtc, nameof(item.UpdatedAtUtc));
            }
            else
            {
                if (inventoryItemToCreate is not null)
                    throw new DbUpdateConcurrencyException("A matching inventory item was created after receipt planning.");
                item = matchingItems[0];
                if (item.Id != receipt.InventoryItemId)
                    throw new DbUpdateConcurrencyException("The matching inventory item changed after receipt planning.");
            }

            ValidateBalances(item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity);
            if (item.AvailableQuantity != expectedAvailableQuantity || item.ReservedQuantity != expectedReservedQuantity
                || item.DistributedQuantity != expectedDistributedQuantity)
                throw new DbUpdateConcurrencyException("Inventory balances changed after receipt planning.");

            var priorReceipts = await db.InventoryReceipts.AsNoTracking()
                .Where(x => x.DonationId == donation.Id && x.DonationItemId == donationItem.Id)
                .ToListAsync(cancellationToken);
            var priorTotal = SumValidReceipts(priorReceipts, reference.CanonicalKey);
            if (priorTotal != expectedPreviouslyReceivedQuantity)
                throw new DbUpdateConcurrencyException("Cumulative receipt quantity changed after receipt planning.");
            var itemReceivedAfter = checked(priorTotal + receipt.ReceivedQuantity);
            if (itemReceivedAfter > donationItem.Quantity)
                throw new InvalidOperationException("Cumulative receipts cannot exceed the donated item quantity.");

            var allDonationItems = await db.DonationItems.AsNoTracking().Where(x => x.DonationId == donation.Id).ToListAsync(cancellationToken);
            if (allDonationItems.Count == 0 || allDonationItems.Any(x => x.Quantity <= 0))
                throw new InvalidOperationException("Donation contains missing or invalid item quantities.");
            var allReceipts = await db.InventoryReceipts.AsNoTracking().Where(x => x.DonationId == donation.Id).ToListAsync(cancellationToken);
            var totalsByItem = new Dictionary<Guid, decimal>();
            foreach (var oldReceipt in allReceipts)
            {
                if (oldReceipt.ReceivedQuantity < 0)
                    throw new InvalidOperationException($"Historical receipt {oldReceipt.Id} has a negative quantity.");
                totalsByItem[oldReceipt.DonationItemId] = checked(totalsByItem.GetValueOrDefault(oldReceipt.DonationItemId) + oldReceipt.ReceivedQuantity);
            }
            totalsByItem[donationItem.Id] = itemReceivedAfter;
            foreach (var donatedItem in allDonationItems)
                if (totalsByItem.GetValueOrDefault(donatedItem.Id) > donatedItem.Quantity)
                    throw new InvalidOperationException("Historical cumulative receipts exceed a donated item quantity.");
            var hasAnyReceived = totalsByItem.Values.Any(quantity => quantity > 0);
            var allItemsReceived = allDonationItems.All(donatedItem => totalsByItem.GetValueOrDefault(donatedItem.Id) == donatedItem.Quantity);
            var resultingDonationStatus = allItemsReceived ? DonationStatus.Received
                : hasAnyReceived ? DonationStatus.PartiallyReceived : donation.Status;

            var availableAfter = checked(expectedAvailableQuantity + receipt.ReceivedQuantity);
            ValidateBalances(availableAfter, expectedReservedQuantity, expectedDistributedQuantity);
            ValidateTransaction(transaction, receipt, availableAfter, expectedAvailableQuantity,
                expectedReservedQuantity, expectedDistributedQuantity);

            var receiptTime = TruncateTimestamp(RequireUtc(receipt.ReceivedAtUtc, nameof(receipt.ReceivedAtUtc)));
            if (transaction.TimestampUtc != receipt.ReceivedAtUtc)
                throw new ValidationException("Receipt and inventory transaction timestamps must match.");
            var donationUpdatedAt = NextTimestamp(donation.UpdatedAtUtc);
            var inventoryUpdatedAt = NextTimestamp(ReadUtc(item.UpdatedAtUtc));

            var donationAffected = await db.Donations.Where(x => x.Id == donation.Id && x.Status == donation.Status
                    && x.UpdatedAtUtc == donation.UpdatedAtUtc)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(x => x.Status, resultingDonationStatus)
                    .SetProperty(x => x.UpdatedAtUtc, donationUpdatedAt), cancellationToken);
            if (donationAffected != 1) throw new DbUpdateConcurrencyException("Donation changed while physical receipt was being recorded.");

            if (createInventoryItem)
            {
                item.AvailableQuantity = availableAfter;
                item.ReservedQuantity = expectedReservedQuantity;
                item.DistributedQuantity = expectedDistributedQuantity;
                item.UpdatedAtUtc = inventoryUpdatedAt;
                db.InventoryItems.Add(item);
                appendedInventoryItem = item;
            }
            else
            {
                var inventoryAffected = await db.InventoryItems.Where(x => x.Id == item.Id
                        && x.AvailableQuantity == expectedAvailableQuantity
                        && x.ReservedQuantity == expectedReservedQuantity
                        && x.DistributedQuantity == expectedDistributedQuantity)
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(x => x.AvailableQuantity, availableAfter)
                        .SetProperty(x => x.UpdatedAtUtc, inventoryUpdatedAt), cancellationToken);
                if (inventoryAffected != 1) throw new DbUpdateConcurrencyException("Inventory changed while physical receipt was being recorded.");
                SynchronizeTrackedItem(item.Id, availableAfter, expectedReservedQuantity, expectedDistributedQuantity, inventoryUpdatedAt);
            }
            SynchronizeTrackedDonation(donation.Id, resultingDonationStatus, donationUpdatedAt);

            if (resultingDonationStatus != donation.Status)
            {
                appendedDonationHistory = new DonationStatusHistory
                {
                    Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = donation.Status,
                    NewStatus = resultingDonationStatus, ActorUserId = receipt.ReceivingActorUserId,
                    TimestampUtc = donationUpdatedAt
                };
                db.DonationStatusHistory.Add(appendedDonationHistory);
            }

            receipt.ReceiptOperationReference = reference.Value;
            receipt.ReceiptOperationReferenceKey = reference.CanonicalKey.ToArray();
            receipt.ReceivedAtUtc = receiptTime;
            transaction.RelatedOperationReference = reference.Value;
            transaction.TimestampUtc = receiptTime;
            db.InventoryReceipts.Add(receipt);
            db.InventoryTransactions.Add(transaction);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            await RollbackQuietlyAsync(tx);
            DetachAdded(receipt);
            DetachAdded(transaction);
            if (appendedDonationHistory is not null) DetachAdded(appendedDonationHistory);
            if (appendedInventoryItem is not null) DetachAdded(appendedInventoryItem);
            await ReloadTrackedItemAsync(receipt.InventoryItemId);
            await ReloadTrackedDonationAsync(receipt.DonationId);
            if (exception is Npgsql.PostgresException postgresException
                && postgresException.SqlState == Npgsql.PostgresErrorCodes.SerializationFailure)
                throw new DbUpdateConcurrencyException("Receipt planning conflicted with a concurrent inventory operation; reload and retry.", exception);
            if (exception is DbUpdateException { InnerException: Npgsql.PostgresException
                { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "UX_InventoryReceipts_OperationReferenceKey" } })
                throw new InvalidOperationException("Receipt operation reference has already been used.", exception);
            throw;
        }
    }

    public async Task<InventoryAllocation?> GetAllocationByIdAsync(Guid allocationId, CancellationToken cancellationToken = default)
    {
        RequireId(allocationId, nameof(allocationId));
        var result = await db.InventoryAllocations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocationId, cancellationToken);
        if (result is not null) NormalizeAllocation(result);
        return result;
    }

    public async Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByInventoryItemIdAsync(Guid inventoryItemId,
        CancellationToken cancellationToken = default)
    {
        RequireId(inventoryItemId, nameof(inventoryItemId));
        var results = await db.InventoryAllocations.AsNoTracking().Where(x => x.InventoryItemId == inventoryItemId)
            .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var result in results) NormalizeAllocation(result);
        return results;
    }

    public async Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByReliefRequestIdAsync(Guid reliefRequestId,
        CancellationToken cancellationToken = default)
    {
        RequireId(reliefRequestId, nameof(reliefRequestId));
        var results = await db.InventoryAllocations.AsNoTracking().Where(x => x.ReliefRequestId == reliefRequestId)
            .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var result in results) NormalizeAllocation(result);
        return results;
    }

    public async Task CreateAllocationAtomicallyAsync(InventoryAllocation allocation, InventoryTransaction transaction,
        decimal expectedAvailableQuantity, decimal expectedReservedQuantity, decimal expectedDistributedQuantity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allocation);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateAllocationEnvelope(allocation, transaction, expectedAvailableQuantity, expectedReservedQuantity,
            expectedDistributedQuantity);
        allocation.CreatedAtUtc = TruncateTimestamp(RequireUtc(allocation.CreatedAtUtc, nameof(allocation.CreatedAtUtc)));
        allocation.UpdatedAtUtc = TruncateTimestamp(RequireUtc(allocation.UpdatedAtUtc, nameof(allocation.UpdatedAtUtc)));
        transaction.TimestampUtc = TruncateTimestamp(RequireUtc(transaction.TimestampUtc, nameof(transaction.TimestampUtc)));
        var operation = OperationReferenceNormalizer.Normalize(transaction.RelatedOperationReference);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        try
        {
            var request = await db.ReliefRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocation.ReliefRequestId, cancellationToken)
                ?? throw new KeyNotFoundException("Relief request was not found.");
            if (request.Status is not ReliefRequestStatus.Approved and not ReliefRequestStatus.PartiallyFulfilled)
                throw new InvalidOperationException("Inventory can only be allocated to an approved relief request.");

            var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocation.InventoryItemId, cancellationToken)
                ?? throw new KeyNotFoundException("Inventory item was not found.");
            ValidateBalances(item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity);
            if (item.AvailableQuantity != expectedAvailableQuantity || item.ReservedQuantity != expectedReservedQuantity
                || item.DistributedQuantity != expectedDistributedQuantity)
                throw new DbUpdateConcurrencyException("Inventory balances changed after allocation planning.");
            var hub = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.ReliefHubId, cancellationToken)
                ?? throw new KeyNotFoundException("Inventory hub was not found.");
            if (!hub.IsActive) throw new InvalidOperationException("Inventory cannot be allocated from an inactive hub.");
            if (allocation.AllocatedQuantity > item.AvailableQuantity)
                throw new InvalidOperationException("Allocation exceeds available stock.");

            var requestedLines = await db.ReliefRequestItems.AsNoTracking()
                .Where(x => x.ReliefRequestId == request.Id).ToListAsync(cancellationToken);
            var matchingLines = requestedLines.Where(line => SameText(line.Category, item.Category.ToString())
                && SameText(line.ItemName, item.Name) && SameText(line.Unit, item.UnitOfMeasurement)).ToList();
            if (matchingLines.Count == 0)
                throw new ValidationException("Inventory item does not match an item on the approved relief request.");
            var requestedQuantity = matchingLines.Aggregate(0m, (sum, line) => checked(sum + line.Quantity));

            // This serializable request-item predicate read ensures concurrent allocations against
            // the same approved request conflict even when sourced from different hubs.
            var existingAllocations = await (from existing in db.InventoryAllocations.AsNoTracking()
                                              join existingItem in db.InventoryItems.AsNoTracking()
                                                  on existing.InventoryItemId equals existingItem.Id
                                                  where existing.ReliefRequestId == request.Id
                                                  && (existing.Status == InventoryAllocationStatus.Allocated
                                                      || existing.Status == InventoryAllocationStatus.Fulfilled)
                                              select new { existing.AllocatedQuantity, existingItem.Category, existingItem.Name, existingItem.UnitOfMeasurement })
                .ToListAsync(cancellationToken);
            var alreadyAllocated = existingAllocations.Where(existing => existing.Category == item.Category
                    && SameText(existing.Name, item.Name) && SameText(existing.UnitOfMeasurement, item.UnitOfMeasurement))
                .Aggregate(0m, (sum, existing) => checked(sum + existing.AllocatedQuantity));
            if (checked(alreadyAllocated + allocation.AllocatedQuantity) > requestedQuantity)
                throw new InvalidOperationException("Allocation would exceed the approved relief-request quantity.");

            var availableAfter = checked(expectedAvailableQuantity - allocation.AllocatedQuantity);
            var reservedAfter = checked(expectedReservedQuantity + allocation.AllocatedQuantity);
            ValidateBalances(availableAfter, reservedAfter, expectedDistributedQuantity);
            if (checked(availableAfter + reservedAfter + expectedDistributedQuantity)
                != checked(expectedAvailableQuantity + expectedReservedQuantity + expectedDistributedQuantity))
                throw new InvalidOperationException("Allocation would violate stock conservation.");
            ValidateTransaction(transaction, allocation.AllocatedQuantity, expectedAvailableQuantity, expectedReservedQuantity,
                expectedDistributedQuantity, availableAfter, reservedAfter, expectedDistributedQuantity,
                InventoryTransactionType.Allocation, allocation.AllocatingActorUserId, operation);

            allocation.CreatedAtUtc = TruncateTimestamp(RequireUtc(allocation.CreatedAtUtc, nameof(allocation.CreatedAtUtc)));
            allocation.UpdatedAtUtc = TruncateTimestamp(RequireUtc(allocation.UpdatedAtUtc, nameof(allocation.UpdatedAtUtc)));
            if (allocation.UpdatedAtUtc < allocation.CreatedAtUtc)
                throw new ValidationException("Allocation update time cannot precede creation time.");
            transaction.RelatedOperationReference = operation.Value;
            transaction.TimestampUtc = TruncateTimestamp(RequireUtc(transaction.TimestampUtc, nameof(transaction.TimestampUtc)));
            var updatedAt = NextTimestamp(ReadUtc(item.UpdatedAtUtc));
            var affected = await db.InventoryItems.Where(x => x.Id == item.Id
                    && x.AvailableQuantity == expectedAvailableQuantity && x.ReservedQuantity == expectedReservedQuantity
                    && x.DistributedQuantity == expectedDistributedQuantity)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.AvailableQuantity, availableAfter)
                    .SetProperty(x => x.ReservedQuantity, reservedAfter).SetProperty(x => x.UpdatedAtUtc, updatedAt), cancellationToken);
            if (affected != 1) throw new DbUpdateConcurrencyException("Inventory changed while allocation was being committed.");

            SynchronizeTrackedItem(item.Id, availableAfter, reservedAfter, expectedDistributedQuantity, updatedAt);
            db.InventoryAllocations.Add(allocation);
            db.InventoryTransactions.Add(transaction);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync(tx);
            DetachAdded(allocation);
            DetachAdded(transaction);
            await ReloadTrackedItemAsync(allocation.InventoryItemId);
            throw;
        }
    }

    public async Task<InventoryTransfer?> GetTransferByIdAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        RequireId(transferId, nameof(transferId));
        var transfer = await db.InventoryTransfers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transferId, cancellationToken);
        if (transfer is not null) NormalizeTransfer(transfer);
        return transfer;
    }

    public async Task<IReadOnlyList<InventoryTransfer>> GetTransfersByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        RequireId(hubId, nameof(hubId));
        var transfers = await db.InventoryTransfers.AsNoTracking()
            .Where(x => x.SourceReliefHubId == hubId || x.DestinationReliefHubId == hubId)
            .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var transfer in transfers) NormalizeTransfer(transfer);
        return transfers;
    }

    public async Task CreatePendingTransferAsync(InventoryTransfer transfer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        transfer.CreatedAtUtc = TruncateTimestamp(RequireUtc(transfer.CreatedAtUtc, nameof(transfer.CreatedAtUtc)));
        transfer.UpdatedAtUtc = TruncateTimestamp(RequireUtc(transfer.UpdatedAtUtc, nameof(transfer.UpdatedAtUtc)));
        if (transfer.ReceivedAtUtc.HasValue)
            transfer.ReceivedAtUtc = TruncateTimestamp(RequireUtc(transfer.ReceivedAtUtc.Value, nameof(transfer.ReceivedAtUtc)));
        ValidateTransfer(transfer);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var source = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transfer.SourceReliefHubId, cancellationToken)
            ?? throw new KeyNotFoundException("Source hub was not found.");
        var destination = await db.ReliefHubs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transfer.DestinationReliefHubId, cancellationToken)
            ?? throw new KeyNotFoundException("Destination hub was not found.");
        if (!source.IsActive || !destination.IsActive)
            throw new InvalidOperationException("Both transfer hubs must be active.");
        var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transfer.SourceInventoryItemId, cancellationToken)
            ?? throw new KeyNotFoundException("Source inventory item was not found.");
        if (item.ReliefHubId != source.Id)
            throw new ValidationException("Source inventory item does not belong to the source hub.");
        ValidateBalances(item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity);
        if (transfer.TransferQuantity > item.AvailableQuantity)
            throw new InvalidOperationException("Transfer quantity exceeds available stock.");

        // Pending transfers express intent only. They never reserve, deduct, or credit stock.
        db.InventoryTransfers.Add(transfer);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    private static void ValidateReceiptEnvelope(InventoryReceipt receipt, InventoryTransaction transaction,
        decimal expectedAvailable, decimal expectedReserved, decimal expectedDistributed, decimal originalDonated,
        decimal expectedPrevious)
    {
        RequireId(receipt.Id, nameof(receipt.Id)); RequireId(receipt.ReliefHubId, nameof(receipt.ReliefHubId));
        RequireId(receipt.InventoryItemId, nameof(receipt.InventoryItemId)); RequireId(receipt.DonationId, nameof(receipt.DonationId));
        RequireId(receipt.DonationItemId, nameof(receipt.DonationItemId)); RequireId(receipt.ReceivingActorUserId, nameof(receipt.ReceivingActorUserId));
        RequireId(transaction.Id, nameof(transaction.Id));
        if (transaction.InventoryItemId != receipt.InventoryItemId)
            throw new ValidationException("Receipt transaction must reference the receipt inventory item.");
        if (receipt.ReceivedQuantity <= 0 || receipt.ReceivedQuantity > 1_000_000m || originalDonated <= 0 || expectedPrevious < 0)
            throw new ValidationException("Receipt quantity and donated quantity must be positive, with nonnegative prior receipts.");
        ValidateBalances(expectedAvailable, expectedReserved, expectedDistributed);
        RequireUtc(receipt.ReceivedAtUtc, nameof(receipt.ReceivedAtUtc));
        RequireUtc(transaction.TimestampUtc, nameof(transaction.TimestampUtc));
    }

    private static void ValidateAllocationEnvelope(InventoryAllocation allocation, InventoryTransaction transaction,
        decimal expectedAvailable, decimal expectedReserved, decimal expectedDistributed)
    {
        RequireId(allocation.Id, nameof(allocation.Id)); RequireId(allocation.InventoryItemId, nameof(allocation.InventoryItemId));
        RequireId(allocation.ReliefRequestId, nameof(allocation.ReliefRequestId)); RequireId(allocation.AllocatingActorUserId, nameof(allocation.AllocatingActorUserId));
        RequireId(transaction.Id, nameof(transaction.Id));
        if (transaction.InventoryItemId != allocation.InventoryItemId)
            throw new ValidationException("Allocation transaction must reference the allocation inventory item.");
        if (allocation.AllocatedQuantity <= 0 || allocation.AllocatedQuantity > 1_000_000m)
            throw new ValidationException("Allocation quantity must be positive and within the supported range.");
        if (allocation.Status != InventoryAllocationStatus.Allocated)
            throw new ValidationException("New inventory allocation status must be Allocated.");
        ValidateBalances(expectedAvailable, expectedReserved, expectedDistributed);
        RequireUtc(allocation.CreatedAtUtc, nameof(allocation.CreatedAtUtc));
        RequireUtc(allocation.UpdatedAtUtc, nameof(allocation.UpdatedAtUtc));
        RequireUtc(transaction.TimestampUtc, nameof(transaction.TimestampUtc));
        if (allocation.UpdatedAtUtc < allocation.CreatedAtUtc)
            throw new ValidationException("Allocation update time cannot precede creation time.");
    }

    private static void ValidateTransaction(InventoryTransaction transaction, InventoryReceipt receipt,
        decimal availableAfter, decimal availableBefore, decimal reservedBefore, decimal distributedBefore)
    {
        if (transaction.Type != InventoryTransactionType.Receipt || transaction.Quantity != receipt.ReceivedQuantity
            || transaction.ActorUserId != receipt.ReceivingActorUserId)
            throw new ValidationException("Inventory transaction does not match the physical receipt.");
        var normalized = OperationReferenceNormalizer.Normalize(transaction.RelatedOperationReference);
        var reference = OperationReferenceNormalizer.Normalize(receipt.ReceiptOperationReference);
        if (!OperationReferenceNormalizer.KeysEqual(normalized.CanonicalKey, reference.CanonicalKey))
            throw new ValidationException("Receipt and inventory transaction operation references must match.");
        ValidateTransactionBalances(transaction, availableBefore, reservedBefore, distributedBefore,
            availableAfter, reservedBefore, distributedBefore);
    }

    private static void ValidateTransaction(InventoryTransaction transaction, decimal quantity, decimal availableBefore,
        decimal reservedBefore, decimal distributedBefore, decimal availableAfter, decimal reservedAfter,
        decimal distributedAfter, InventoryTransactionType type, Guid actorId, NormalizedOperationReference operation)
    {
        RequireId(transaction.Id, nameof(transaction.Id)); RequireId(transaction.InventoryItemId, nameof(transaction.InventoryItemId));
        RequireId(transaction.ActorUserId, nameof(transaction.ActorUserId));
        if (transaction.Type != type || transaction.Quantity != quantity || transaction.ActorUserId != actorId)
            throw new ValidationException("Inventory transaction does not match the requested operation.");
        var actualOperation = OperationReferenceNormalizer.Normalize(transaction.RelatedOperationReference);
        if (!OperationReferenceNormalizer.KeysEqual(actualOperation.CanonicalKey, operation.CanonicalKey))
            throw new ValidationException("Inventory transaction operation reference is invalid.");
        ValidateTransactionBalances(transaction, availableBefore, reservedBefore, distributedBefore,
            availableAfter, reservedAfter, distributedAfter);
        ValidateUtcAligned(transaction.TimestampUtc, nameof(transaction.TimestampUtc));
    }

    private static void ValidateTransactionBalances(InventoryTransaction transaction, decimal availableBefore,
        decimal reservedBefore, decimal distributedBefore, decimal availableAfter, decimal reservedAfter, decimal distributedAfter)
    {
        if (transaction.AvailableQuantityBefore != availableBefore || transaction.ReservedQuantityBefore != reservedBefore
            || transaction.DistributedQuantityBefore != distributedBefore || transaction.AvailableQuantityAfter != availableAfter
            || transaction.ReservedQuantityAfter != reservedAfter || transaction.DistributedQuantityAfter != distributedAfter)
            throw new ValidationException("Inventory transaction balance snapshots do not match the operation.");
        ValidateBalances(transaction.AvailableQuantityBefore, transaction.ReservedQuantityBefore, transaction.DistributedQuantityBefore);
        ValidateBalances(transaction.AvailableQuantityAfter, transaction.ReservedQuantityAfter, transaction.DistributedQuantityAfter);
    }

    private static decimal SumValidReceipts(IEnumerable<InventoryReceipt> receipts, ReadOnlySpan<byte> attemptedKey)
    {
        decimal total = 0;
        foreach (var old in receipts)
        {
            if (old.ReceivedQuantity < 0)
                throw new InvalidOperationException($"Historical receipt {old.Id} has a negative quantity.");
            NormalizedOperationReference canonical;
            try { canonical = OperationReferenceNormalizer.NormalizeHistorical(old.ReceiptOperationReference); }
            catch (ValidationException ex) { throw new InvalidOperationException($"Historical receipt {old.Id} has an invalid reference.", ex); }
            if (!old.ReceiptOperationReferenceKey.AsSpan().SequenceEqual(canonical.CanonicalKey))
                throw new InvalidOperationException($"Historical receipt {old.Id} has a noncanonical operation-reference key.");
            if (OperationReferenceNormalizer.KeysEqual(canonical.CanonicalKey, attemptedKey))
                throw new InvalidOperationException("Receipt operation reference has already been used.");
            total = checked(total + old.ReceivedQuantity);
        }
        return total;
    }

    private void SynchronizeTrackedItem(Guid itemId, decimal available, decimal reserved, decimal distributed, DateTime updatedAtUtc)
    {
        var tracked = db.InventoryItems.Local.SingleOrDefault(x => x.Id == itemId);
        if (tracked is null) return;
        var entry = db.Entry(tracked);
        Sync(entry.Property(x => x.AvailableQuantity), available);
        Sync(entry.Property(x => x.ReservedQuantity), reserved);
        Sync(entry.Property(x => x.DistributedQuantity), distributed);
        Sync(entry.Property(x => x.UpdatedAtUtc), updatedAtUtc);
    }

    private void SynchronizeTrackedDonation(Guid donationId, DonationStatus status, DateTime updatedAtUtc)
    {
        var tracked = db.Donations.Local.SingleOrDefault(x => x.Id == donationId);
        if (tracked is null) return;
        var entry = db.Entry(tracked);
        Sync(entry.Property(x => x.Status), status);
        Sync(entry.Property(x => x.UpdatedAtUtc), updatedAtUtc);
    }

    private void SynchronizeTrackedHub(ReliefHub proposed, DateTime updatedAtUtc)
    {
        var tracked = db.ReliefHubs.Local.SingleOrDefault(x => x.Id == proposed.Id);
        if (tracked is null) return;
        var entry = db.Entry(tracked);
        Sync(entry.Property(x => x.Name), proposed.Name);
        Sync(entry.Property(x => x.Address), proposed.Address);
        Sync(entry.Property(x => x.District), proposed.District);
        Sync(entry.Property(x => x.Latitude), proposed.Latitude);
        Sync(entry.Property(x => x.Longitude), proposed.Longitude);
        Sync(entry.Property(x => x.ContactName), proposed.ContactName);
        Sync(entry.Property(x => x.ContactPhone), proposed.ContactPhone);
        Sync(entry.Property(x => x.ContactEmail), proposed.ContactEmail);
        Sync(entry.Property(x => x.IsActive), proposed.IsActive);
        Sync(entry.Property(x => x.UpdatedAtUtc), updatedAtUtc);
    }

    private static void Sync<TEntity, TProperty>(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<TEntity, TProperty> property,
        TProperty value) where TEntity : class
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }

    private async Task ReloadTrackedItemAsync(Guid itemId)
    {
        var tracked = db.InventoryItems.Local.SingleOrDefault(x => x.Id == itemId);
        if (tracked is not null && db.Entry(tracked).State != EntityState.Added)
        {
            try { await db.Entry(tracked).ReloadAsync(CancellationToken.None); }
            catch { db.Entry(tracked).State = EntityState.Detached; }
        }
    }

    private async Task ReloadTrackedDonationAsync(Guid donationId)
    {
        var tracked = db.Donations.Local.SingleOrDefault(x => x.Id == donationId);
        if (tracked is not null && db.Entry(tracked).State != EntityState.Added)
        {
            try { await db.Entry(tracked).ReloadAsync(CancellationToken.None); }
            catch { db.Entry(tracked).State = EntityState.Detached; }
        }
    }

    private async Task RollbackQuietlyAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx)
    {
        try { await tx.RollbackAsync(CancellationToken.None); }
        catch { /* Keep the primary persistence failure. */ }
    }

    private void DetachAdded<TEntity>(TEntity entity) where TEntity : class
    {
        var entry = db.Entry(entity);
        if (entry.State == EntityState.Added) entry.State = EntityState.Detached;
    }

    private DateTime NextTimestamp(DateTime current)
    {
        current = ReadUtc(current);
        var now = TruncateTimestamp(_clock.GetUtcNow().UtcDateTime);
        if (now > current) return now;
        if (current.Ticks > DateTime.MaxValue.Ticks - 10)
            throw new ValidationException("Timestamp cannot be advanced further.");
        return new DateTime(current.Ticks + 10, DateTimeKind.Utc);
    }

    private static void ValidateHubFields(ReliefHub hub)
    {
        RequireLength(hub.Name, 120, nameof(hub.Name));
        RequireLength(hub.Address, 500, nameof(hub.Address));
        RequireLength(hub.District, 100, nameof(hub.District));
        OptionalLength(hub.ContactName, 120, nameof(hub.ContactName));
        OptionalLength(hub.ContactPhone, 32, nameof(hub.ContactPhone));
        OptionalLength(hub.ContactEmail, 254, nameof(hub.ContactEmail));
        if (hub.Latitude.HasValue != hub.Longitude.HasValue || hub.Latitude is < -90 or > 90 || hub.Longitude is < -180 or > 180)
            throw new ValidationException("Hub coordinates must be a valid latitude and longitude pair.");
    }

    private static void ValidateTransfer(InventoryTransfer transfer)
    {
        RequireId(transfer.Id, nameof(transfer.Id));
        RequireId(transfer.SourceReliefHubId, nameof(transfer.SourceReliefHubId));
        RequireId(transfer.DestinationReliefHubId, nameof(transfer.DestinationReliefHubId));
        RequireId(transfer.SourceInventoryItemId, nameof(transfer.SourceInventoryItemId));
        RequireId(transfer.InitiatingActorUserId, nameof(transfer.InitiatingActorUserId));
        if (transfer.DestinationInventoryItemId == Guid.Empty)
            throw new ValidationException("Destination inventory item ID cannot be empty.");
        if (transfer.SourceReliefHubId == transfer.DestinationReliefHubId)
            throw new ValidationException("Source and destination hubs must differ.");
        if (transfer.TransferQuantity <= 0 || transfer.TransferQuantity > 1_000_000m)
            throw new ValidationException("Transfer quantity must be positive and within the supported range.");
        if (transfer.Status != InventoryTransferStatus.Pending || transfer.ReceivedAtUtc.HasValue)
            throw new ValidationException("A new transfer must remain Pending and cannot be marked received.");
        ValidateUtcAligned(transfer.CreatedAtUtc, nameof(transfer.CreatedAtUtc));
        ValidateUtcAligned(transfer.UpdatedAtUtc, nameof(transfer.UpdatedAtUtc));
        if (transfer.UpdatedAtUtc < transfer.CreatedAtUtc)
            throw new ValidationException("Transfer update time cannot precede creation time.");
    }

    private static void ValidateBalances(decimal available, decimal reserved, decimal distributed)
    {
        if (available < 0 || reserved < 0 || distributed < 0)
            throw new InvalidOperationException("Inventory balances cannot be negative.");
    }

    private static void RequireId(Guid id, string name)
    {
        if (id == Guid.Empty) throw new ValidationException($"{name} must be a nonempty identifier.");
    }

    private static void RequireText(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ValidationException($"{name} is required.");
    }

    private static void RequireLength(string value, int max, string name)
    {
        RequireText(value, name);
        if (value.Length > max) throw new ValidationException($"{name} cannot exceed {max} characters.");
    }

    private static void OptionalLength(string? value, int max, string name)
    {
        if (value is not null && (string.IsNullOrWhiteSpace(value) || value.Length > max))
            throw new ValidationException($"{name} must be nonblank and no longer than {max} characters when supplied.");
    }

    private static bool SameText(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static DateTime RequireUtc(DateTime value, string name) =>
        value.Kind == DateTimeKind.Utc ? value : throw new ValidationException($"{name} must be UTC.");

    private static void ValidateStoredUtc(DateTime value, string name)
    {
        RequireUtc(value, name);
        if (value.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException($"{name} does not match PostgreSQL microsecond precision.");
    }

    private static void ValidateUtcAligned(DateTime value, string name)
    {
        RequireUtc(value, name);
        if (value.Ticks % 10 != 0) throw new ValidationException($"{name} must match PostgreSQL microsecond precision.");
    }

    private static DateTime ReadUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime TruncateTimestamp(DateTime value) =>
        new(value.Ticks - value.Ticks % 10, DateTimeKind.Utc);

    private static void NormalizeHub(ReliefHub hub)
    {
        hub.CreatedAtUtc = ReadUtc(hub.CreatedAtUtc);
        hub.UpdatedAtUtc = ReadUtc(hub.UpdatedAtUtc);
    }

    private static void NormalizeAllocation(InventoryAllocation allocation)
    {
        allocation.CreatedAtUtc = ReadUtc(allocation.CreatedAtUtc);
        allocation.UpdatedAtUtc = ReadUtc(allocation.UpdatedAtUtc);
    }

    private static void NormalizeTransfer(InventoryTransfer transfer)
    {
        transfer.CreatedAtUtc = ReadUtc(transfer.CreatedAtUtc);
        transfer.UpdatedAtUtc = ReadUtc(transfer.UpdatedAtUtc);
        if (transfer.ReceivedAtUtc.HasValue) transfer.ReceivedAtUtc = ReadUtc(transfer.ReceivedAtUtc.Value);
    }
}
