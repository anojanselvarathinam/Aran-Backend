namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Persistence contract for delivery aggregates. Implementations must load all items,
/// assignments, confirmations, and history needed by the calling business operation. Repository
/// entities are not API response contracts; services must return privacy-safe DTOs. Server-side
/// authorization must verify actor identity and route permissions before repository writes.
/// </summary>
public interface IDeliveryRepository
{
    /// <summary>Retrieves a complete delivery aggregate, or null if it does not exist.</summary>
    Task<ReliefDelivery?> GetByIdAsync(Guid deliveryId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves deliveries associated with an assigned actor.</summary>
    Task<IReadOnlyList<ReliefDelivery>> GetByAssignedActorAsync(Guid actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves deliveries associated with a donation.</summary>
    Task<IReadOnlyList<ReliefDelivery>> GetByDonationIdAsync(Guid donationId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves deliveries associated with an inventory transfer.</summary>
    Task<IReadOnlyList<ReliefDelivery>> GetByInventoryTransferIdAsync(Guid inventoryTransferId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves deliveries associated with a relief request ID without defining a relief request entity.</summary>
    Task<IReadOnlyList<ReliefDelivery>> GetByReliefRequestIdAsync(Guid reliefRequestId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves status history for a delivery in chronological order.</summary>
    Task<IReadOnlyList<DeliveryStatusHistory>> GetStatusHistoryAsync(Guid deliveryId, CancellationToken cancellationToken = default);

    /// <summary>Creates a delivery aggregate with its items and initial status history atomically.</summary>
    Task CreateAsync(ReliefDelivery delivery, CancellationToken cancellationToken = default);

    /// <summary>Retrieves assignments associated with a delivery.</summary>
    Task<IReadOnlyList<DeliveryAssignment>> GetAssignmentsAsync(Guid deliveryId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves the active pending or accepted assignment for a delivery, if any.</summary>
    Task<DeliveryAssignment?> GetActiveAssignmentAsync(Guid deliveryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically saves a new assignment and its delivery status-history transition. Must prevent
    /// multiple active assignments, revalidate current assignment/status and expected UpdatedAtUtc,
    /// and report conflicts. Caller must provide server-verified actor identity and route authorization.
    /// </summary>
    Task SaveAssignmentAtomicallyAsync(
        DeliveryAssignment assignment,
        DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically saves assignment acceptance or rejection with resulting delivery state and history.
    /// Must verify the assignment still belongs to the delivery and actor, revalidate expected
    /// assignment/delivery state, preserve prior assignments, and report conflicts.
    /// </summary>
    Task SaveAssignmentResponseAtomicallyAsync(
        DeliveryAssignment assignment,
        DeliveryAssignmentStatus expectedAssignmentStatus,
        DateTime expectedAssignmentAssignedAtUtc,
        DeliveryStatusHistory? statusHistory,
        DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically persists pickup quantities, pickup timestamp, delivery status, and status history.
    /// Must reject repeated pickup, enforce planned quantity limits, preserve history, and revalidate
    /// expected delivery status and UpdatedAtUtc before committing.
    /// </summary>
    Task SavePickupAtomicallyAsync(
        Guid deliveryId,
        IReadOnlyList<DeliveryItem> updatedItems,
        DateTime pickedUpAtUtc,
        DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically persists a validated status transition and its history. Terminal deliveries must
    /// not return to active states. Revalidate expected status and UpdatedAtUtc; expected status
    /// alone is not sufficient concurrency protection, so conflicts must also compare the expected
    /// timestamp or an equivalent persistence concurrency state.
    /// </summary>
    Task SaveStatusTransitionAtomicallyAsync(
        Guid deliveryId,
        DeliveryStatus newStatus,
        string? normalizedReason,
        DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Retrieves all confirmation item records for a delivery.</summary>
    Task<IReadOnlyList<DeliveryConfirmation>> GetConfirmationsAsync(Guid deliveryId, CancellationToken cancellationToken = default);

    /// <summary>Checks whether an OperationReference-V1 canonical key exists for this delivery using exact byte equality.</summary>
    Task<bool> ConfirmationOperationReferenceExistsAsync(Guid deliveryId, ReadOnlyMemory<byte> canonicalOperationReferenceKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically persists confirmation records, per-item received quantities, delivery outcome,
    /// completion time, and status history. Multiple item confirmation rows for one operation must
    /// be supported. Preserve the trimmed original reference, derive and verify each persisted bytea
    /// key through <see cref="Aran.Api.Common.OperationReferenceNormalizer"/> (OperationReference-V1),
    /// and enforce exact binary-key equality; this intentionally replaces ordinal-ignore-case
    /// semantics. Prevent repeated
    /// ordinary final confirmation; revalidate planned, picked-up, and received quantities and reject
    /// over-confirmation. Preserve server-calculated missing quantities and provisional full, partial,
    /// and zero-receipt outcomes. Compare expected delivery status and UpdatedAtUtc (status alone is
    /// insufficient). Lock the delivery aggregate row for the transaction, then re-read its current
    /// status, item quantities, confirmation history, and operation-reference use while holding that
    /// lock before writing. This serializes same-delivery operations even when the item-level unique
    /// index would permit disjoint item sets under one reference. Future inventory settlement must
    /// coordinate atomically with this operation; this method must never claim settlement occurred
    /// unless it was actually included and committed.
    /// </summary>
    Task ConfirmReceiptAtomicallyAsync(
        Guid deliveryId,
        IReadOnlyList<DeliveryConfirmation> confirmations,
        IReadOnlyList<DeliveryItem> updatedItems,
        DeliveryStatus resultingStatus,
        DateTime? completedAtUtc,
        DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default);
}
