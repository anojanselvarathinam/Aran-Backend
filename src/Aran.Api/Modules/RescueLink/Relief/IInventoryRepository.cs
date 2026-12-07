namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Persistence contract for relief hubs and inventory. Implementations must use concurrency-safe
/// writes, preserve transaction history, and report conflicts rather than silently overwriting
/// stock. These domain records are not API response contracts; services must map privacy-safe DTOs.
/// </summary>
public interface IInventoryRepository
{
    /// <summary>Returns a hub by ID, or null if it does not exist.</summary>
    Task<ReliefHub?> GetHubByIdAsync(Guid hubId, CancellationToken cancellationToken = default);

    /// <summary>Lists hubs, optionally filtering by active state.</summary>
    Task<IReadOnlyList<ReliefHub>> ListHubsAsync(bool? isActive = null, CancellationToken cancellationToken = default);

    /// <summary>Creates a hub.</summary>
    Task CreateHubAsync(ReliefHub hub, CancellationToken cancellationToken = default);

    /// <summary>Updates a hub only if the expected current state matches; reports conflicts.</summary>
    Task UpdateHubAsync(ReliefHub hub, bool expectedIsActive, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default);

    /// <summary>Returns an inventory item by ID, or null if it does not exist.</summary>
    Task<InventoryItem?> GetInventoryItemByIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default);

    /// <summary>Lists inventory items belonging to a hub.</summary>
    Task<IReadOnlyList<InventoryItem>> GetInventoryItemsByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default);

    /// <summary>Finds matching items by hub, category, name, and unit of measurement.</summary>
    Task<IReadOnlyList<InventoryItem>> FindMatchingInventoryItemsAsync(Guid hubId, Aran.Api.Modules.RescueLink.Donations.DonationCategory category, string name, string unitOfMeasurement, CancellationToken cancellationToken = default);

    /// <summary>Returns transaction history for one inventory item.</summary>
    Task<IReadOnlyList<InventoryTransaction>> GetTransactionsByInventoryItemIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default);

    /// <summary>Checks exact byte equality for an OperationReference-V1 canonical receipt key.</summary>
    Task<bool> ReceiptOperationReferenceExistsAsync(ReadOnlyMemory<byte> canonicalOperationReferenceKey, CancellationToken cancellationToken = default);

    /// <summary>Returns receipt history for a donation item across every hub.</summary>
    Task<IReadOnlyList<InventoryReceipt>> GetReceiptsByDonationItemAsync(Guid donationId, Guid donationItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically records a physical receipt, applies the inventory balances, and appends its transaction.
    /// Must revalidate operation-reference uniqueness, current balances, donation quantity and cumulative
    /// receipts under concurrency control; prevent duplicate receipts and cumulative over-receipt. It must
    /// derive and verify the persisted bytea key through <see cref="Aran.Api.Common.OperationReferenceNormalizer"/>
    /// (OperationReference-V1); duplicate keys use exact binary equality. Acceptance alone must
    /// never increase stock. The expected balances protect against stale operation plans. When no matching
    /// hub inventory item exists, a candidate may be supplied; the implementation must query for a matching
    /// item inside the serializable transaction before inserting it. The indexed hub/category predicate read
    /// and insert must remain in that transaction so concurrent first receipts cannot create duplicates.
    /// </summary>
    Task RecordPhysicalReceiptAtomicallyAsync(
        InventoryReceipt receipt,
        InventoryTransaction transaction,
        decimal expectedAvailableQuantity,
        decimal expectedReservedQuantity,
        decimal expectedDistributedQuantity,
        decimal originalDonatedQuantity,
        decimal expectedPreviouslyReceivedQuantity,
        CancellationToken cancellationToken = default,
        InventoryItem? inventoryItemToCreate = null);

    /// <summary>Returns an allocation by ID, or null if it does not exist.</summary>
    Task<InventoryAllocation?> GetAllocationByIdAsync(Guid allocationId, CancellationToken cancellationToken = default);

    /// <summary>Lists allocations for an inventory item.</summary>
    Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByInventoryItemIdAsync(Guid inventoryItemId, CancellationToken cancellationToken = default);

    /// <summary>Lists allocations for a relief request without requiring a local relief-request entity.</summary>
    Task<IReadOnlyList<InventoryAllocation>> GetAllocationsByReliefRequestIdAsync(Guid reliefRequestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically creates an allocation, updates available/reserved balances, and appends its transaction.
    /// The service must provide server-verified approval for the exact relief request; persistence must
    /// revalidate expected balances, prevent negative balances and concurrent over-allocation, preserve
    /// available + reserved + distributed stock, and report conflicts rather than overwrite balances.
    /// </summary>
    Task CreateAllocationAtomicallyAsync(
        InventoryAllocation allocation,
        InventoryTransaction transaction,
        decimal expectedAvailableQuantity,
        decimal expectedReservedQuantity,
        decimal expectedDistributedQuantity,
        CancellationToken cancellationToken = default);

    /// <summary>Returns a transfer by ID, or null if it does not exist.</summary>
    Task<InventoryTransfer?> GetTransferByIdAsync(Guid transferId, CancellationToken cancellationToken = default);

    /// <summary>Lists transfers associated with a hub as source or destination.</summary>
    Task<IReadOnlyList<InventoryTransfer>> GetTransfersByHubIdAsync(Guid hubId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists a Pending transfer record only. It must not change inventory balances; dispatch and
    /// receipt settlement are outside this contract. Future execution must atomically update source
    /// and destination stock and append corresponding transaction history.
    /// </summary>
    Task CreatePendingTransferAsync(InventoryTransfer transfer, CancellationToken cancellationToken = default);
}
