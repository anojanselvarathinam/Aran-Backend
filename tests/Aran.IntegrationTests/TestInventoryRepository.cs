using System.ComponentModel.DataAnnotations;
using Aran.Api.Common;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;

namespace Aran.IntegrationTests;

/// <summary>
/// Isolated HTTP test store. Relational atomicity and concurrency are exercised separately by
/// InventoryRepositoryTests against SQLite; this store exists only to test routing and HTTP behavior.
/// </summary>
internal sealed class TestInventoryRepository : IInventoryRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ReliefHub> _hubs = [];
    private readonly Dictionary<Guid, InventoryItem> _items = [];
    private readonly Dictionary<Guid, InventoryReceipt> _receipts = [];
    private readonly Dictionary<Guid, InventoryAllocation> _allocations = [];
    private readonly Dictionary<Guid, InventoryTransfer> _transfers = [];
    private readonly Dictionary<Guid, List<InventoryTransaction>> _transactions = [];

    public void Seed(ReliefHub hub, params InventoryItem[] items)
    {
        lock (_gate)
        {
            _hubs[hub.Id] = Copy(hub);
            foreach (var item in items) _items[item.Id] = Copy(item);
        }
    }

    public Task<ReliefHub?> GetHubByIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_hubs.TryGetValue(hubId, out var hub) ? Copy(hub) : null);
    }

    public Task<IReadOnlyList<ReliefHub>> ListHubsAsync(bool? isActive = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<ReliefHub>>(_hubs.Values
            .Where(hub => !isActive.HasValue || hub.IsActive == isActive.Value)
            .OrderBy(hub => hub.Name).Select(Copy).ToArray());
    }

    public Task CreateHubAsync(ReliefHub hub, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_hubs.TryAdd(hub.Id, Copy(hub))) throw new InvalidOperationException("Duplicate test hub.");
        }
        return Task.CompletedTask;
    }

    public Task UpdateHubAsync(ReliefHub hub, bool expectedIsActive, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_hubs.TryGetValue(hub.Id, out var current)) throw new KeyNotFoundException();
            if (current.IsActive != expectedIsActive || current.UpdatedAtUtc != expectedUpdatedAtUtc)
                throw new DbUpdateConcurrencyException("Stale test hub update.");
            _hubs[hub.Id] = Copy(hub);
        }
        return Task.CompletedTask;
    }

    public Task<InventoryItem?> GetInventoryItemByIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_items.TryGetValue(inventoryItemId, out var item) ? Copy(item) : null);
    }

    public Task<IReadOnlyList<InventoryItem>> GetInventoryItemsByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryItem>>(_items.Values
            .Where(item => item.ReliefHubId == hubId).Select(Copy).ToArray());
    }

    public Task<IReadOnlyList<InventoryItem>> FindMatchingInventoryItemsAsync(Guid hubId, DonationCategory category,
        string name, string unitOfMeasurement, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryItem>>(_items.Values.Where(item =>
            item.ReliefHubId == hubId && item.Category == category && SameText(item.Name, name)
            && SameText(item.UnitOfMeasurement, unitOfMeasurement)).Select(Copy).ToArray());
    }

    public Task<IReadOnlyList<InventoryTransaction>> GetTransactionsByInventoryItemIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryTransaction>>(_transactions
            .GetValueOrDefault(inventoryItemId, []).Select(Copy).ToArray());
    }

    public Task<bool> ReceiptOperationReferenceExistsAsync(ReadOnlyMemory<byte> canonicalOperationReferenceKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_receipts.Values.Any(receipt =>
            receipt.ReceiptOperationReferenceKey.AsSpan().SequenceEqual(canonicalOperationReferenceKey.Span)));
    }

    public Task<IReadOnlyList<InventoryReceipt>> GetReceiptsByDonationItemAsync(Guid donationId, Guid donationItemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryReceipt>>(_receipts.Values
            .Where(receipt => receipt.DonationId == donationId && receipt.DonationItemId == donationItemId)
            .Select(Copy).ToArray());
    }

    public Task RecordPhysicalReceiptAtomicallyAsync(InventoryReceipt receipt, InventoryTransaction transaction,
        decimal expectedAvailableQuantity, decimal expectedReservedQuantity, decimal expectedDistributedQuantity,
        decimal originalDonatedQuantity, decimal expectedPreviouslyReceivedQuantity,
        CancellationToken cancellationToken = default, InventoryItem? inventoryItemToCreate = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var reference = OperationReferenceNormalizer.Normalize(receipt.ReceiptOperationReference);
            if (_receipts.Values.Any(old => old.ReceiptOperationReferenceKey.AsSpan().SequenceEqual(reference.CanonicalKey)))
                throw new InvalidOperationException("Receipt operation reference has already been used.");
            var matching = _items.Values.Where(item => item.ReliefHubId == receipt.ReliefHubId
                && item.Category == (inventoryItemToCreate?.Category ?? _items.GetValueOrDefault(receipt.InventoryItemId)?.Category)
                && SameText(item.Name, inventoryItemToCreate?.Name ?? _items.GetValueOrDefault(receipt.InventoryItemId)?.Name ?? "")
                && SameText(item.UnitOfMeasurement, inventoryItemToCreate?.UnitOfMeasurement ?? _items.GetValueOrDefault(receipt.InventoryItemId)?.UnitOfMeasurement ?? ""))
                .ToList();
            InventoryItem item;
            if (matching.Count > 1) throw new InvalidOperationException("Multiple matching test inventory items.");
            if (matching.Count == 0)
            {
                if (inventoryItemToCreate is null || inventoryItemToCreate.Id != receipt.InventoryItemId)
                    throw new DbUpdateConcurrencyException("Test inventory catalog changed.");
                item = Copy(inventoryItemToCreate);
            }
            else
            {
                if (inventoryItemToCreate is not null || matching[0].Id != receipt.InventoryItemId)
                    throw new DbUpdateConcurrencyException("Test inventory catalog changed.");
                item = matching[0];
            }
            if (item.AvailableQuantity != expectedAvailableQuantity || item.ReservedQuantity != expectedReservedQuantity
                || item.DistributedQuantity != expectedDistributedQuantity)
                throw new DbUpdateConcurrencyException("Stale test inventory receipt.");
            var previous = _receipts.Values.Where(old => old.DonationId == receipt.DonationId && old.DonationItemId == receipt.DonationItemId)
                .Sum(old => old.ReceivedQuantity);
            if (previous != expectedPreviouslyReceivedQuantity || checked(previous + receipt.ReceivedQuantity) > originalDonatedQuantity)
                throw new InvalidOperationException("Test receipt exceeds donated quantity.");
            item.AvailableQuantity = checked(item.AvailableQuantity + receipt.ReceivedQuantity);
            item.UpdatedAtUtc = receipt.ReceivedAtUtc;
            _items[item.Id] = item;
            var savedReceipt = Copy(receipt);
            savedReceipt.ReceiptOperationReference = reference.Value;
            savedReceipt.ReceiptOperationReferenceKey = reference.CanonicalKey.ToArray();
            _receipts[receipt.Id] = savedReceipt;
            _transactions.GetOrAdd(receipt.InventoryItemId).Add(Copy(transaction));
        }
        return Task.CompletedTask;
    }

    public Task<InventoryAllocation?> GetAllocationByIdAsync(Guid allocationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_allocations.TryGetValue(allocationId, out var value) ? Copy(value) : null);
    }

    public Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByInventoryItemIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryAllocation>>(_allocations.Values.Where(x => x.InventoryItemId == inventoryItemId).Select(Copy).ToArray());
    }

    public Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByReliefRequestIdAsync(Guid reliefRequestId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryAllocation>>(_allocations.Values.Where(x => x.ReliefRequestId == reliefRequestId).Select(Copy).ToArray());
    }

    public Task CreateAllocationAtomicallyAsync(InventoryAllocation allocation, InventoryTransaction transaction,
        decimal expectedAvailableQuantity, decimal expectedReservedQuantity, decimal expectedDistributedQuantity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_items.TryGetValue(allocation.InventoryItemId, out var item)) throw new KeyNotFoundException("Test inventory item missing.");
            if (item.AvailableQuantity != expectedAvailableQuantity || item.ReservedQuantity != expectedReservedQuantity
                || item.DistributedQuantity != expectedDistributedQuantity || item.AvailableQuantity < allocation.AllocatedQuantity)
                throw new DbUpdateConcurrencyException("Insufficient or stale test stock.");
            item.AvailableQuantity -= allocation.AllocatedQuantity;
            item.ReservedQuantity += allocation.AllocatedQuantity;
            item.UpdatedAtUtc = allocation.UpdatedAtUtc;
            _allocations.Add(allocation.Id, Copy(allocation));
            _items[item.Id] = item;
            _transactions.GetOrAdd(item.Id).Add(Copy(transaction));
        }
        return Task.CompletedTask;
    }

    public Task<InventoryTransfer?> GetTransferByIdAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_transfers.TryGetValue(transferId, out var value) ? Copy(value) : null);
    }

    public Task<IReadOnlyList<InventoryTransfer>> GetTransfersByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<InventoryTransfer>>(_transfers.Values
            .Where(x => x.SourceReliefHubId == hubId || x.DestinationReliefHubId == hubId).Select(Copy).ToArray());
    }

    public Task CreatePendingTransferAsync(InventoryTransfer transfer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) _transfers.Add(transfer.Id, Copy(transfer));
        return Task.CompletedTask;
    }

    private static bool SameText(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    private static ReliefHub Copy(ReliefHub x) => new()
    {
        Id = x.Id, Name = x.Name, Address = x.Address, District = x.District, Latitude = x.Latitude,
        Longitude = x.Longitude, ContactName = x.ContactName, ContactPhone = x.ContactPhone,
        ContactEmail = x.ContactEmail, IsActive = x.IsActive, CreatedAtUtc = x.CreatedAtUtc, UpdatedAtUtc = x.UpdatedAtUtc
    };
    private static InventoryItem Copy(InventoryItem x) => new()
    {
        Id = x.Id, ReliefHubId = x.ReliefHubId, Name = x.Name, Category = x.Category,
        UnitOfMeasurement = x.UnitOfMeasurement, AvailableQuantity = x.AvailableQuantity,
        ReservedQuantity = x.ReservedQuantity, DistributedQuantity = x.DistributedQuantity, UpdatedAtUtc = x.UpdatedAtUtc
    };
    private static InventoryReceipt Copy(InventoryReceipt x) => new()
    {
        Id = x.Id, ReliefHubId = x.ReliefHubId, InventoryItemId = x.InventoryItemId, DonationId = x.DonationId,
        DonationItemId = x.DonationItemId, ReceivedQuantity = x.ReceivedQuantity, ReceivingActorUserId = x.ReceivingActorUserId,
        ReceiptOperationReference = x.ReceiptOperationReference, ReceiptOperationReferenceKey = x.ReceiptOperationReferenceKey.ToArray(),
        Notes = x.Notes, ReceivedAtUtc = x.ReceivedAtUtc
    };
    private static InventoryTransaction Copy(InventoryTransaction x) => new()
    {
        Id = x.Id, InventoryItemId = x.InventoryItemId, Type = x.Type, Quantity = x.Quantity,
        AvailableQuantityBefore = x.AvailableQuantityBefore, ReservedQuantityBefore = x.ReservedQuantityBefore,
        DistributedQuantityBefore = x.DistributedQuantityBefore, AvailableQuantityAfter = x.AvailableQuantityAfter,
        ReservedQuantityAfter = x.ReservedQuantityAfter, DistributedQuantityAfter = x.DistributedQuantityAfter,
        RelatedOperationReference = x.RelatedOperationReference, ActorUserId = x.ActorUserId, TimestampUtc = x.TimestampUtc
    };
    private static InventoryAllocation Copy(InventoryAllocation x) => new()
    {
        Id = x.Id, InventoryItemId = x.InventoryItemId, ReliefRequestId = x.ReliefRequestId,
        AllocatedQuantity = x.AllocatedQuantity, Status = x.Status, AllocatingActorUserId = x.AllocatingActorUserId,
        CreatedAtUtc = x.CreatedAtUtc, UpdatedAtUtc = x.UpdatedAtUtc
    };
    private static InventoryTransfer Copy(InventoryTransfer x) => new()
    {
        Id = x.Id, SourceReliefHubId = x.SourceReliefHubId, DestinationReliefHubId = x.DestinationReliefHubId,
        SourceInventoryItemId = x.SourceInventoryItemId, DestinationInventoryItemId = x.DestinationInventoryItemId,
        TransferQuantity = x.TransferQuantity, Status = x.Status, InitiatingActorUserId = x.InitiatingActorUserId,
        CreatedAtUtc = x.CreatedAtUtc, UpdatedAtUtc = x.UpdatedAtUtc, ReceivedAtUtc = x.ReceivedAtUtc
    };
}

internal static class TestDictionaryExtensions
{
    public static List<T> GetOrAdd<TKey, T>(this Dictionary<TKey, List<T>> source, TKey key) where TKey : notnull
    {
        if (!source.TryGetValue(key, out var list)) source[key] = list = [];
        return list;
    }
}
