using System.ComponentModel.DataAnnotations;
using System.Data;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Shelters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// EF Core delivery persistence. All state changes use a serializable transaction and a
/// conditional update of the delivery row (the aggregate lock/CAS) before child writes.
/// Authorization must be established by the calling service; this repository does not invent
/// volunteer eligibility, hub-staff authority, or receiving authority.
/// </summary>
public sealed class DeliveryRepository(AranDbContext db) : IDeliveryRepository
{
    public async Task<ReliefDelivery?> GetByIdAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        var value = await Aggregate().SingleOrDefaultAsync(x => x.Id == deliveryId, cancellationToken);
        if (value is not null) Normalize(value);
        return value;
    }

    public async Task<IReadOnlyList<ReliefDelivery>> GetByAssignedActorAsync(Guid actorUserId, CancellationToken cancellationToken = default)
    {
        RequireId(actorUserId, nameof(actorUserId));
        return await ReadList(Aggregate().Where(d => d.Assignments.Any(a => a.AssignedActorUserId == actorUserId)), cancellationToken);
    }

    public async Task<IReadOnlyList<ReliefDelivery>> GetByDonationIdAsync(Guid donationId, CancellationToken cancellationToken = default)
    {
        RequireId(donationId, nameof(donationId));
        return await ReadList(Aggregate().Where(d => d.DonationId == donationId), cancellationToken);
    }

    public async Task<IReadOnlyList<ReliefDelivery>> GetByInventoryTransferIdAsync(Guid inventoryTransferId, CancellationToken cancellationToken = default)
    {
        RequireId(inventoryTransferId, nameof(inventoryTransferId));
        return await ReadList(Aggregate().Where(d => d.InventoryTransferId == inventoryTransferId), cancellationToken);
    }

    public async Task<IReadOnlyList<ReliefDelivery>> GetByReliefRequestIdAsync(Guid reliefRequestId, CancellationToken cancellationToken = default)
    {
        RequireId(reliefRequestId, nameof(reliefRequestId));
        return await ReadList(Aggregate().Where(d => d.ReliefRequestId == reliefRequestId), cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryStatusHistory>> GetStatusHistoryAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        var rows = await db.DeliveryStatusHistory.AsNoTracking().Where(x => x.DeliveryId == deliveryId)
            .OrderBy(x => x.TimestampUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var row in rows) row.TimestampUtc = ReadUtc(row.TimestampUtc);
        return rows;
    }

    public async Task CreateAsync(ReliefDelivery delivery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ValidateNewAggregate(delivery);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await ValidateRouteAsync(delivery, cancellationToken);
        await ValidateAssigneesAsync(delivery, cancellationToken);
        db.ReliefDeliveries.Add(delivery);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryAssignment>> GetAssignmentsAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        var rows = await db.DeliveryAssignments.AsNoTracking().Where(x => x.DeliveryId == deliveryId)
            .OrderBy(x => x.AssignedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var row in rows) Normalize(row);
        return rows;
    }

    public async Task<DeliveryAssignment?> GetActiveAssignmentAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        var rows = await db.DeliveryAssignments.AsNoTracking().Where(x => x.DeliveryId == deliveryId
                && (x.Status == DeliveryAssignmentStatus.Pending || x.Status == DeliveryAssignmentStatus.Accepted))
            .ToListAsync(cancellationToken);
        if (rows.Count > 1) throw new InvalidOperationException("Stored delivery has multiple active assignments.");
        if (rows.Count == 1) Normalize(rows[0]);
        return rows.SingleOrDefault();
    }

    public async Task SaveAssignmentAtomicallyAsync(DeliveryAssignment assignment, DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus, DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment); ArgumentNullException.ThrowIfNull(statusHistory);
        ValidateAssignment(assignment);
        ValidateExpected(expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
        if (assignment.Status != DeliveryAssignmentStatus.Pending || assignment.RespondedAtUtc.HasValue
            || expectedDeliveryStatus != DeliveryStatus.PendingAssignment)
            throw new ValidationException("A new assignment requires a pending assignment delivery.");
        ValidateHistory(statusHistory, assignment.DeliveryId, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned,
            assignment.AssignedByUserId, assignment.AssignedAtUtc);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var delivery = await db.ReliefDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == assignment.DeliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Delivery was not found.");
        if (delivery.Status != expectedDeliveryStatus || ReadUtc(delivery.UpdatedAtUtc) != expectedDeliveryUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("Delivery changed before assignment.");
        await ValidateAssignmentForDeliveryAsync(delivery, assignment, cancellationToken);
        if (await HasActiveAssignmentAsync(assignment.DeliveryId, cancellationToken))
            throw new DbUpdateConcurrencyException("Delivery already has an active assignment.");
        await UpdateDeliveryAsync(assignment.DeliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc,
            DeliveryStatus.Assigned, assignment.AssignedAtUtc, cancellationToken);
        db.DeliveryAssignments.Add(assignment);
        db.DeliveryStatusHistory.Add(statusHistory);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task SaveAssignmentResponseAtomicallyAsync(DeliveryAssignment assignment,
        DeliveryAssignmentStatus expectedAssignmentStatus, DateTime expectedAssignmentAssignedAtUtc,
        DeliveryStatusHistory? statusHistory, DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ValidateAssignment(assignment); ValidateExpected(expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
        ValidateUtc(expectedAssignmentAssignedAtUtc, nameof(expectedAssignmentAssignedAtUtc));
        if (expectedAssignmentStatus != DeliveryAssignmentStatus.Pending
            || assignment.Status is not (DeliveryAssignmentStatus.Accepted or DeliveryAssignmentStatus.Rejected)
            || assignment.RespondedAtUtc is not DateTime responseAt)
            throw new ValidationException("Only a pending assignment may be accepted or rejected.");
        responseAt = NormalizeUtc(responseAt, nameof(assignment.RespondedAtUtc));
        if (responseAt < expectedAssignmentAssignedAtUtc) throw new ValidationException("Response precedes assignment.");
        var resultingDeliveryStatus = assignment.Status == DeliveryAssignmentStatus.Accepted
            ? DeliveryStatus.Accepted : DeliveryStatus.PendingAssignment;
        if (expectedDeliveryStatus != DeliveryStatus.Assigned)
            throw new InvalidOperationException("Assignment response requires an Assigned delivery.");
        if (assignment.Status == DeliveryAssignmentStatus.Rejected && string.IsNullOrWhiteSpace(assignment.RejectionReason))
            throw new ValidationException("A rejected assignment requires a reason.");
        if (assignment.Status == DeliveryAssignmentStatus.Accepted && assignment.RejectionReason is not null)
            throw new ValidationException("Accepted assignments cannot have a rejection reason.");
        if (statusHistory is null) throw new ValidationException("Assignment response history is required.");
        var responseReason = assignment.Status == DeliveryAssignmentStatus.Rejected
            ? RequireReason(assignment.RejectionReason!) : null;
        assignment.RejectionReason = responseReason;
        if (statusHistory.Reason != responseReason)
            throw new ValidationException("Assignment status history reason does not match the response.");
        ValidateHistory(statusHistory, assignment.DeliveryId, DeliveryStatus.Assigned, resultingDeliveryStatus,
            statusHistory.ActorUserId, responseAt);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var existing = await db.DeliveryAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == assignment.Id
            && x.DeliveryId == assignment.DeliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Assignment does not belong to this delivery.");
        if (existing.Status != expectedAssignmentStatus || ReadUtc(existing.AssignedAtUtc) != expectedAssignmentAssignedAtUtc
            || existing.AssignedActorUserId != assignment.AssignedActorUserId || existing.ActorType != assignment.ActorType
            || existing.AssignedByUserId != assignment.AssignedByUserId)
            throw new DbUpdateConcurrencyException("Assignment changed before its response.");
        var responseDelivery = await db.ReliefDeliveries.AsNoTracking().SingleAsync(x => x.Id == assignment.DeliveryId, cancellationToken);
        await VerifyProgressActorAsync(responseDelivery, existing, statusHistory.ActorUserId, cancellationToken, requireAccepted: false);
        await UpdateDeliveryAsync(assignment.DeliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc,
            resultingDeliveryStatus, responseAt, cancellationToken);
        var assignmentRows = await db.DeliveryAssignments.Where(x => x.Id == assignment.Id && x.DeliveryId == assignment.DeliveryId
                && x.Status == expectedAssignmentStatus && x.AssignedAtUtc == expectedAssignmentAssignedAtUtc
                && x.AssignedActorUserId == assignment.AssignedActorUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, assignment.Status)
                .SetProperty(x => x.RespondedAtUtc, responseAt)
                .SetProperty(x => x.RejectionReason, assignment.RejectionReason), cancellationToken);
        if (assignmentRows != 1) throw new DbUpdateConcurrencyException("Assignment response conflicted with another operation.");
        db.DeliveryStatusHistory.Add(statusHistory);
        SyncAssignment(assignment);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task SavePickupAtomicallyAsync(Guid deliveryId, IReadOnlyList<DeliveryItem> updatedItems,
        DateTime pickedUpAtUtc, DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(updatedItems);
        ArgumentNullException.ThrowIfNull(statusHistory);
        if (updatedItems.Count == 0) throw new ValidationException("At least one pickup item is required.");
        pickedUpAtUtc = NormalizeUtc(pickedUpAtUtc, nameof(pickedUpAtUtc));
        ValidateExpected(expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
        if (expectedDeliveryStatus != DeliveryStatus.Accepted) throw new InvalidOperationException("Pickup requires an Accepted delivery.");
        ValidateHistory(statusHistory, deliveryId, DeliveryStatus.Accepted, DeliveryStatus.PickedUp, statusHistory.ActorUserId, pickedUpAtUtc);
        if (updatedItems.Any(x => x is null || x.DeliveryId != deliveryId || x.Id == Guid.Empty)
            || updatedItems.Select(x => x.Id).Distinct().Count() != updatedItems.Count)
            throw new ValidationException("Pickup items must be unique and belong to this delivery.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var delivery = await db.ReliefDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Delivery was not found.");
        if (delivery.Status != expectedDeliveryStatus || ReadUtc(delivery.UpdatedAtUtc) != expectedDeliveryUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("Delivery changed before pickup.");
        var activeAssignments = await db.DeliveryAssignments.AsNoTracking().Where(x => x.DeliveryId == deliveryId
                && x.Status == DeliveryAssignmentStatus.Accepted).ToListAsync(cancellationToken);
        if (activeAssignments.Count != 1) throw new InvalidOperationException("Pickup requires one accepted assignment.");
        await VerifyProgressActorAsync(delivery, activeAssignments[0], statusHistory.ActorUserId, cancellationToken);
        await UpdateDeliveryAsync(deliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc,
            DeliveryStatus.PickedUp, pickedUpAtUtc, cancellationToken, pickedUpAtUtc: pickedUpAtUtc);
        foreach (var proposed in updatedItems)
        {
            ValidateItem(proposed);
            var current = await db.DeliveryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == proposed.Id && x.DeliveryId == deliveryId, cancellationToken)
                ?? throw new ValidationException("Pickup references an unknown delivery item.");
            if (current.PickedUpQuantity != 0 || current.ConfirmedReceivedQuantity != 0
                || proposed.PlannedQuantity != current.PlannedQuantity || proposed.ConfirmedReceivedQuantity != 0
                || proposed.PickedUpQuantity <= 0 || proposed.PickedUpQuantity > current.PlannedQuantity
                || !SameItemIdentity(current, proposed))
                throw new ValidationException("Pickup quantities or item relationships are invalid or already recorded.");
            var count = await db.DeliveryItems.Where(x => x.Id == proposed.Id && x.DeliveryId == deliveryId
                    && x.PickedUpQuantity == 0 && x.ConfirmedReceivedQuantity == 0 && x.PlannedQuantity == current.PlannedQuantity)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.PickedUpQuantity, proposed.PickedUpQuantity), cancellationToken);
            if (count != 1) throw new DbUpdateConcurrencyException("Pickup item changed concurrently.");
        }
        db.DeliveryStatusHistory.Add(statusHistory);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task SaveStatusTransitionAtomicallyAsync(Guid deliveryId, DeliveryStatus newStatus, string? normalizedReason,
        DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus, DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(statusHistory);
        if (!Enum.IsDefined(newStatus)) throw new ValidationException("Invalid delivery status.");
        if (normalizedReason is not null) normalizedReason = RequireReason(normalizedReason);
        var allowed = expectedDeliveryStatus switch
        {
            DeliveryStatus.PickedUp => newStatus == DeliveryStatus.InTransit,
            DeliveryStatus.InTransit => newStatus == DeliveryStatus.AwaitingConfirmation,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException("Delivery status transition is not permitted.");
        ValidateHistory(statusHistory, deliveryId, expectedDeliveryStatus, newStatus, statusHistory.ActorUserId, statusHistory.TimestampUtc);
        if (statusHistory.Reason != normalizedReason) throw new ValidationException("Status history reason does not match the normalized reason.");
        var timestamp = NormalizeUtc(statusHistory.TimestampUtc, nameof(statusHistory.TimestampUtc));
        ValidateExpected(expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var delivery = await db.ReliefDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Delivery was not found.");
        if (delivery.Status != expectedDeliveryStatus || ReadUtc(delivery.UpdatedAtUtc) != expectedDeliveryUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("Delivery changed before status transition.");
        var acceptedAssignment = await db.DeliveryAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.DeliveryId == deliveryId
            && x.Status == DeliveryAssignmentStatus.Accepted, cancellationToken)
            ?? throw new InvalidOperationException("An accepted assignment is required for delivery progress.");
        await VerifyProgressActorAsync(delivery, acceptedAssignment, statusHistory.ActorUserId, cancellationToken);
        await UpdateDeliveryAsync(deliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc, newStatus, timestamp, cancellationToken);
        db.DeliveryStatusHistory.Add(statusHistory);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryConfirmation>> GetConfirmationsAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        var rows = await db.DeliveryConfirmations.AsNoTracking().Where(x => x.DeliveryId == deliveryId)
            .OrderBy(x => x.ConfirmedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var row in rows) Normalize(row);
        return rows;
    }

    public async Task<bool> ConfirmationOperationReferenceExistsAsync(Guid deliveryId,
        ReadOnlyMemory<byte> canonicalOperationReferenceKey, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId));
        if (canonicalOperationReferenceKey.IsEmpty) throw new ValidationException("A canonical OperationReference-V1 key is required.");
        var key = canonicalOperationReferenceKey.ToArray();
        return await db.DeliveryConfirmations.AsNoTracking().AnyAsync(x => x.DeliveryId == deliveryId
            && x.ConfirmationOperationReferenceKey == key, cancellationToken);
    }

    public async Task ConfirmReceiptAtomicallyAsync(Guid deliveryId, IReadOnlyList<DeliveryConfirmation> confirmations,
        IReadOnlyList<DeliveryItem> updatedItems, DeliveryStatus resultingStatus, DateTime? completedAtUtc,
        DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        RequireId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(updatedItems); ArgumentNullException.ThrowIfNull(statusHistory);
        if (expectedDeliveryStatus != DeliveryStatus.AwaitingConfirmation || confirmations.Count == 0
            || resultingStatus is not (DeliveryStatus.AwaitingConfirmation or DeliveryStatus.PartiallyDelivered or DeliveryStatus.Delivered))
            throw new InvalidOperationException("Ordinary receipt confirmation requires an AwaitingConfirmation delivery.");
        if (confirmations.Any(x => x is null || x.DeliveryId != deliveryId || x.Id == Guid.Empty)
            || confirmations.Select(x => x.DeliveryItemId).Distinct().Count() != confirmations.Count)
            throw new ValidationException("Confirmation records must be unique and belong to this delivery.");
        if (updatedItems.Any(x => x is null || x.DeliveryId != deliveryId || x.Id == Guid.Empty)
            || updatedItems.Select(x => x.Id).Distinct().Count() != updatedItems.Count)
            throw new ValidationException("Updated items must be unique and belong to this delivery.");
        ValidateExpected(expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
        var operation = OperationReferenceNormalizer.Normalize(confirmations[0].ConfirmationOperationReference);
        foreach (var confirmation in confirmations)
        {
            var normalized = OperationReferenceNormalizer.Normalize(confirmation.ConfirmationOperationReference);
            if (!OperationReferenceNormalizer.KeysEqual(normalized.CanonicalKey, operation.CanonicalKey)
                || normalized.Value != confirmation.ConfirmationOperationReference
                || !normalized.CanonicalKey.AsSpan().SequenceEqual(confirmation.ConfirmationOperationReferenceKey))
                throw new ValidationException("Confirmation records must use the normalized original operation reference and its OperationReference-V1 key.");
            if (confirmation.ConfirmedReceivedQuantity < 0 || confirmation.MissingQuantity < 0
                || confirmation.ConfirmedReceivedQuantity > 1_000_000m || confirmation.MissingQuantity > 1_000_000m)
                throw new ValidationException("Confirmation quantities are outside the supported range.");
            NormalizeUtc(confirmation.ConfirmedAtUtc, nameof(confirmation.ConfirmedAtUtc));
            RequireId(confirmation.ConfirmingActorUserId, nameof(confirmation.ConfirmingActorUserId));
        }
        var confirmedAt = NormalizeUtc(confirmations[0].ConfirmedAtUtc, nameof(DeliveryConfirmation.ConfirmedAtUtc));
        if (confirmations.Any(x => NormalizeUtc(x.ConfirmedAtUtc, nameof(x.ConfirmedAtUtc)) != confirmedAt))
            throw new ValidationException("All item rows in a confirmation operation must share one timestamp.");
        if (statusHistory.NewStatus != resultingStatus || statusHistory.PreviousStatus != expectedDeliveryStatus
            || statusHistory.DeliveryId != deliveryId || statusHistory.TimestampUtc != confirmedAt
            || confirmations.Any(x => x.ConfirmingActorUserId != statusHistory.ActorUserId))
            throw new ValidationException("Confirmation status history does not match the confirmation event.");
        RequireId(statusHistory.Id, nameof(statusHistory.Id));
        RequireId(statusHistory.ActorUserId, nameof(statusHistory.ActorUserId));
        NormalizeUtc(statusHistory.TimestampUtc, nameof(statusHistory.TimestampUtc));
        if (resultingStatus is DeliveryStatus.Delivered or DeliveryStatus.PartiallyDelivered)
        {
            if (completedAtUtc is null || NormalizeUtc(completedAtUtc.Value, nameof(completedAtUtc)) != confirmedAt)
                throw new ValidationException("Terminal receipt outcomes require a matching completion timestamp.");
        }
        else if (completedAtUtc.HasValue) throw new ValidationException("Zero receipt must not complete a delivery.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        // The conditional parent update is the aggregate write lock and concurrency check. It
        // happens before re-reading child state, including on PostgreSQL; all writes roll back
        // together if any validation or uniqueness constraint fails.
        await UpdateDeliveryAsync(deliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc,
            resultingStatus, confirmedAt, cancellationToken, completedAtUtc: completedAtUtc, setCompleted: true);
        var current = await db.DeliveryItems.AsNoTracking().Where(x => x.DeliveryId == deliveryId)
            .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var previousConfirmations = await db.DeliveryConfirmations.AsNoTracking().Where(x => x.DeliveryId == deliveryId)
            .ToListAsync(cancellationToken);
        if (previousConfirmations.Count != 0 || current.Count == 0 || !current.Any(x => x.PickedUpQuantity > 0))
            throw new InvalidOperationException("Ordinary final confirmation has already occurred or no item was picked up.");
        if (current.Any(x => x.PlannedQuantity <= 0 || x.PickedUpQuantity < 0 || x.PickedUpQuantity > x.PlannedQuantity
            || x.ConfirmedReceivedQuantity != 0))
            throw new ValidationException("Persisted delivery item quantities are inconsistent for first confirmation.");
        var byConfirmation = confirmations.ToDictionary(x => x.DeliveryItemId);
        var picked = current.Where(x => x.PickedUpQuantity > 0).ToDictionary(x => x.Id);
        if (byConfirmation.Count != picked.Count || byConfirmation.Keys.Any(id => !picked.ContainsKey(id)))
            throw new ValidationException("Every picked-up item and no unpicked item must be confirmed exactly once.");
        if (updatedItems.Count != picked.Count || updatedItems.Any(x => !picked.ContainsKey(x.Id)))
            throw new ValidationException("Updated quantities must cover every picked-up item exactly once.");
        var updatedById = updatedItems.ToDictionary(x => x.Id);
        var anyReceived = false;
        var allPlannedReceived = true;
        foreach (var currentItem in picked.Values)
        {
            var confirmation = byConfirmation[currentItem.Id];
            var proposed = updatedById[currentItem.Id];
            var missing = checked(currentItem.PickedUpQuantity - confirmation.ConfirmedReceivedQuantity);
            if (confirmation.ConfirmedReceivedQuantity > currentItem.PickedUpQuantity
                || confirmation.MissingQuantity != missing || proposed.ConfirmedReceivedQuantity != confirmation.ConfirmedReceivedQuantity
                || proposed.PickedUpQuantity != currentItem.PickedUpQuantity || proposed.PlannedQuantity != currentItem.PlannedQuantity
                || !SameItemIdentity(currentItem, proposed))
                throw new ValidationException("Confirmation quantity or item relationship is inconsistent with the picked-up item.");
            anyReceived |= confirmation.ConfirmedReceivedQuantity > 0;
            allPlannedReceived &= confirmation.ConfirmedReceivedQuantity == currentItem.PlannedQuantity;
        }
        var computedStatus = !anyReceived ? DeliveryStatus.AwaitingConfirmation
            : allPlannedReceived ? DeliveryStatus.Delivered : DeliveryStatus.PartiallyDelivered;
        if (computedStatus != resultingStatus) throw new ValidationException("Resulting delivery status does not match item-level receipt quantities.");
        var duplicate = await db.DeliveryConfirmations.AsNoTracking().AnyAsync(x => x.DeliveryId == deliveryId
            && x.ConfirmationOperationReferenceKey == operation.CanonicalKey, cancellationToken);
        if (duplicate) throw new InvalidOperationException("Confirmation operation reference has already been used for this delivery.");
        foreach (var item in picked.Values)
        {
            var proposed = updatedById[item.Id];
            var count = await db.DeliveryItems.Where(x => x.Id == item.Id && x.DeliveryId == deliveryId
                    && x.PlannedQuantity == item.PlannedQuantity && x.PickedUpQuantity == item.PickedUpQuantity
                    && x.ConfirmedReceivedQuantity == 0)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfirmedReceivedQuantity, proposed.ConfirmedReceivedQuantity), cancellationToken);
            if (count != 1) throw new DbUpdateConcurrencyException("Delivery item changed during confirmation.");
        }
        db.DeliveryConfirmations.AddRange(confirmations);
        db.DeliveryStatusHistory.Add(statusHistory);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        // Inventory balances and transfer settlement are intentionally not touched here. A future
        // integration must include them in this aggregate transaction before claiming settlement.
    }

    private IQueryable<ReliefDelivery> Aggregate() => db.ReliefDeliveries.AsNoTracking().AsSplitQuery()
        .Include(x => x.Items).Include(x => x.Assignments).Include(x => x.Confirmations).Include(x => x.StatusHistory);

    private async Task<IReadOnlyList<ReliefDelivery>> ReadList(IQueryable<ReliefDelivery> query, CancellationToken ct)
    {
        var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync(ct);
        foreach (var row in rows) Normalize(row);
        return rows;
    }

    private async Task ValidateRouteAsync(ReliefDelivery d, CancellationToken ct)
    {
        var route = d.RouteType;
        if (!Enum.IsDefined(route)) throw new ValidationException("Invalid delivery route type.");
        if (d.DonationId == Guid.Empty || d.InventoryTransferId == Guid.Empty || d.ReliefRequestId == Guid.Empty
            || d.SourceReliefHubId == Guid.Empty || d.DestinationReliefHubId == Guid.Empty || d.DestinationShelterId == Guid.Empty)
            throw new ValidationException("Optional delivery references cannot be empty GUIDs.");
        var donorRoute = route is DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter;
        var transferRoute = route == DeliveryRouteType.HubToHub;
        var requestRoute = route == DeliveryRouteType.HubToShelter;
        var expectedRefs = route switch
        {
            DeliveryRouteType.DonorToHub => d.DonationId.HasValue && d.DestinationReliefHubId.HasValue && !d.InventoryTransferId.HasValue && !d.ReliefRequestId.HasValue && !d.SourceReliefHubId.HasValue && !d.DestinationShelterId.HasValue,
            DeliveryRouteType.DonorToShelter => d.DonationId.HasValue && d.DestinationShelterId.HasValue && !d.InventoryTransferId.HasValue && !d.ReliefRequestId.HasValue && !d.SourceReliefHubId.HasValue && !d.DestinationReliefHubId.HasValue,
            DeliveryRouteType.HubToHub => d.InventoryTransferId.HasValue && d.SourceReliefHubId.HasValue && d.DestinationReliefHubId.HasValue && !d.DonationId.HasValue && !d.ReliefRequestId.HasValue && !d.DestinationShelterId.HasValue,
            DeliveryRouteType.HubToShelter => d.ReliefRequestId.HasValue && d.SourceReliefHubId.HasValue && d.DestinationShelterId.HasValue && !d.DonationId.HasValue && !d.InventoryTransferId.HasValue && !d.DestinationReliefHubId.HasValue,
            _ => false
        };
        if (!expectedRefs || d.SourceReliefHubId == d.DestinationReliefHubId && d.SourceReliefHubId.HasValue)
            throw new ValidationException("Delivery route references are missing, conflicting, or unrelated to the route.");
        if (d.Items is null || d.Items.Count == 0) throw new ValidationException("Delivery requires at least one item.");
        foreach (var i in d.Items) ValidateItem(i);
        if (d.Items.Select(i => i.DonationItemId).Where(x => x.HasValue).Distinct().Count() != d.Items.Count(i => i.DonationItemId.HasValue)
            || d.Items.Select(i => i.InventoryAllocationId).Where(x => x.HasValue).Distinct().Count() != d.Items.Count(i => i.InventoryAllocationId.HasValue)
            || d.Items.Select(i => i.InventoryItemId).Where(x => x.HasValue).Distinct().Count() != d.Items.Count(i => i.InventoryItemId.HasValue))
            throw new ValidationException("Delivery contains duplicate source item references.");

        if (donorRoute)
        {
            var donation = await db.Donations.AsNoTracking().Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == d.DonationId, ct) ?? throw new KeyNotFoundException("Donation was not found.");
            if (donation.Status != DonationStatus.Accepted) throw new InvalidOperationException("Only accepted donations can be delivered.");
            if (d.Items.Any(i => !i.DonationItemId.HasValue || i.InventoryItemId.HasValue || i.InventoryAllocationId.HasValue))
                throw new ValidationException("Donor routes must use donation item references only.");
            foreach (var item in d.Items)
            {
                var source = donation.Items.SingleOrDefault(x => x.Id == item.DonationItemId)
                    ?? throw new ValidationException("Donation item does not belong to the specified donation.");
                if (item.Name != source.Name || item.Category != source.Category || item.UnitOfMeasurement != source.UnitOfMeasurement)
                    throw new ValidationException("Delivery item details do not match the persisted donation item.");
                var alreadyPlanned = await db.DeliveryItems.Where(x => x.DonationItemId == source.Id)
                    .SumAsync(x => (decimal?)x.PlannedQuantity, ct) ?? 0m;
                if (alreadyPlanned < 0 || checked(alreadyPlanned + item.PlannedQuantity) > source.Quantity)
                    throw new InvalidOperationException("Planned delivery quantity exceeds the remaining donated quantity.");
            }
        }

        if (transferRoute)
        {
            if (d.Items.Count != 1)
                throw new ValidationException("Hub-to-hub transfers require exactly one source inventory item.");
            var transferItem = d.Items.Single();
            if (!transferItem.InventoryItemId.HasValue || transferItem.DonationItemId.HasValue || transferItem.InventoryAllocationId.HasValue)
                throw new ValidationException("Hub-to-hub transfers require exactly one source inventory item.");
            var transfer = await db.InventoryTransfers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d.InventoryTransferId, ct)
                ?? throw new KeyNotFoundException("Inventory transfer was not found.");
            if (transfer.Status != InventoryTransferStatus.Pending || transfer.SourceReliefHubId != d.SourceReliefHubId
                || transfer.DestinationReliefHubId != d.DestinationReliefHubId || transfer.SourceInventoryItemId != d.Items.Single().InventoryItemId
                || transfer.TransferQuantity <= 0)
                throw new ValidationException("Delivery does not match the pending inventory transfer.");
            var alreadyPlanned = await db.ReliefDeliveries.Where(x => x.InventoryTransferId == transfer.Id)
                .SelectMany(x => x.Items).SumAsync(x => (decimal?)x.PlannedQuantity, ct) ?? 0m;
            if (alreadyPlanned < 0 || checked(alreadyPlanned + d.Items.Single().PlannedQuantity) > transfer.TransferQuantity)
                throw new InvalidOperationException("Delivery quantity exceeds the remaining transfer quantity.");
            await ValidateInventorySourceAsync(transferItem, d.SourceReliefHubId!.Value, ct);
            var sourceInventory = await db.InventoryItems.AsNoTracking().SingleAsync(x => x.Id == transfer.SourceInventoryItemId, ct);
            if (sourceInventory.AvailableQuantity < 0 || sourceInventory.ReservedQuantity < 0 || sourceInventory.DistributedQuantity < 0)
                throw new InvalidOperationException("Source inventory has invalid negative balances.");
            var activeTransferCommitment = await db.InventoryTransfers.AsNoTracking()
                .Where(x => x.SourceInventoryItemId == sourceInventory.Id
                    && (x.Status == InventoryTransferStatus.Pending || x.Status == InventoryTransferStatus.InTransit))
                .SumAsync(x => (decimal?)x.TransferQuantity, ct) ?? 0m;
            if (activeTransferCommitment < 0 || activeTransferCommitment > sourceInventory.AvailableQuantity)
                throw new InvalidOperationException("Pending transfer commitments exceed current available stock.");
        }

        if (requestRoute)
        {
            var request = await db.ReliefRequests.AsNoTracking().Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == d.ReliefRequestId, ct) ?? throw new KeyNotFoundException("Relief request was not found.");
            if (request.Status is not ReliefRequestStatus.Approved and not ReliefRequestStatus.PartiallyFulfilled)
                throw new InvalidOperationException("Relief request is not approved for fulfillment.");
            if (d.Items.Any(i => !i.InventoryAllocationId.HasValue || !i.InventoryItemId.HasValue || i.DonationItemId.HasValue))
                throw new ValidationException("Hub-to-shelter items require matching inventory allocations.");
            foreach (var item in d.Items)
            {
                var allocation = await db.InventoryAllocations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.InventoryAllocationId, ct)
                    ?? throw new KeyNotFoundException("Inventory allocation was not found.");
                if (allocation.Status != InventoryAllocationStatus.Allocated || allocation.InventoryItemId != item.InventoryItemId
                    || allocation.ReliefRequestId != request.Id)
                    throw new ValidationException("Allocation is not an active allocation for this request and inventory item.");
                var inventory = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocation.InventoryItemId, ct)
                    ?? throw new KeyNotFoundException("Allocated inventory item was not found.");
                if (inventory.ReliefHubId != d.SourceReliefHubId || item.Name != inventory.Name || item.Category != inventory.Category
                    || item.UnitOfMeasurement != inventory.UnitOfMeasurement)
                    throw new ValidationException("Allocation item does not match the source hub and trusted inventory catalog.");
                var requestLine = request.Items.SingleOrDefault(x => string.Equals(x.ItemName, inventory.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Unit, inventory.UnitOfMeasurement, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Category, inventory.Category.ToString(), StringComparison.OrdinalIgnoreCase));
                if (requestLine is null) throw new ValidationException("Inventory item does not match an approved relief request line.");
                var alreadyPlanned = await db.DeliveryItems.Where(x => x.InventoryAllocationId == allocation.Id)
                    .SumAsync(x => (decimal?)x.PlannedQuantity, ct) ?? 0m;
                if (alreadyPlanned < 0 || checked(alreadyPlanned + item.PlannedQuantity) > allocation.AllocatedQuantity)
                    throw new InvalidOperationException("Delivery quantity exceeds the remaining allocation.");
            }
        }
        if (d.Items.Any(i => i.InventoryItemId.HasValue && !transferRoute && !requestRoute))
            throw new ValidationException("Inventory item references are not valid for this route.");

        if (d.SourceReliefHubId.HasValue) await RequireActiveHubAsync(d.SourceReliefHubId.Value, ct);
        if (d.DestinationReliefHubId.HasValue) await RequireActiveHubAsync(d.DestinationReliefHubId.Value, ct);
        if (d.DestinationShelterId.HasValue)
        {
            var shelter = await db.Shelters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d.DestinationShelterId, ct)
                ?? throw new KeyNotFoundException("Destination shelter was not found.");
            if (!shelter.IsVerified) throw new InvalidOperationException("Destination shelter is not verified.");
        }
    }

    private async Task ValidateAssigneesAsync(ReliefDelivery delivery, CancellationToken ct)
    {
        if (delivery.Assignments is null) throw new ValidationException("Assignment collection is required.");
        if (delivery.Assignments.Count > 1) throw new ValidationException("A delivery cannot start with multiple assignments.");
        foreach (var assignment in delivery.Assignments)
        {
            ValidateAssignment(assignment);
            if (assignment.DeliveryId != delivery.Id || assignment.AssignedByUserId != delivery.CreatedByActorUserId
                || assignment.Status != DeliveryAssignmentStatus.Pending || assignment.RespondedAtUtc.HasValue)
                throw new ValidationException("Initial assignment must be a pending assignment created with the delivery.");
            await ValidateAssignmentForDeliveryAsync(delivery, assignment, ct);
        }
        if (delivery.Assignments.Count == 0 && delivery.Status != DeliveryStatus.PendingAssignment
            || delivery.Assignments.Count == 1 && delivery.Status != DeliveryStatus.Assigned)
            throw new ValidationException("Initial delivery status must agree with its assignment state.");
    }

    private async Task ValidateAssignmentForDeliveryAsync(ReliefDelivery delivery, DeliveryAssignment assignment, CancellationToken ct)
    {
        if (!RouteAllowsActor(delivery.RouteType, assignment.ActorType))
            throw new UnauthorizedAccessException("Actor type is not permitted for this delivery route.");
        if (assignment.ActorType == DeliveryActorType.Donor)
        {
            if (delivery.DonationId is not Guid donationId || donationId == Guid.Empty)
                throw new UnauthorizedAccessException("Donor assignment requires a donation-backed delivery.");
            var ownerId = await db.Donations.AsNoTracking().Where(x => x.Id == donationId)
                .Select(x => (Guid?)x.DonorUserId).SingleOrDefaultAsync(ct);
            if (ownerId != assignment.AssignedActorUserId)
                throw new UnauthorizedAccessException("Donor assignment must match the persisted donation owner.");
            return;
        }
        // The shared schema has no volunteer eligibility or authorized hub-manager record.
        throw new InvalidOperationException(assignment.ActorType == DeliveryActorType.Volunteer
            ? "Volunteer assignment is blocked until a trusted volunteer eligibility provider is integrated."
            : "Hub staff assignment is blocked until a trusted hub-management authorization provider is integrated.");
    }

    private async Task VerifyProgressActorAsync(ReliefDelivery delivery, DeliveryAssignment assignment, Guid actorId,
        CancellationToken ct, bool requireAccepted = true)
    {
        RequireId(actorId, nameof(actorId));
        if (assignment.DeliveryId != delivery.Id || assignment.AssignedActorUserId != actorId
            || requireAccepted && assignment.Status != DeliveryAssignmentStatus.Accepted
            || !requireAccepted && assignment.Status != DeliveryAssignmentStatus.Pending)
            throw new UnauthorizedAccessException(requireAccepted
                ? "Progress actor must be the accepted assignee for this delivery."
                : "Only the assigned actor may respond to a pending assignment.");
        if (assignment.ActorType != DeliveryActorType.Donor)
            throw new InvalidOperationException(assignment.ActorType == DeliveryActorType.Volunteer
                ? "Volunteer eligibility verification is unavailable; delivery progress is blocked."
                : "Hub-management authorization is unavailable; delivery progress is blocked.");
        if (delivery.RouteType is not (DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter)
            || delivery.DonationId is not Guid donationId || donationId == Guid.Empty)
            throw new UnauthorizedAccessException("Only the owner of a donation-backed route may act as its donor assignee.");
        var owner = await db.Donations.AsNoTracking().Where(x => x.Id == donationId)
            .Select(x => (Guid?)x.DonorUserId).SingleOrDefaultAsync(ct);
        if (owner != actorId) throw new UnauthorizedAccessException("Delivery progress actor does not own the source donation.");
    }

    private async Task ValidateInventorySourceAsync(DeliveryItem item, Guid hubId, CancellationToken ct)
    {
        var source = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.InventoryItemId, ct)
            ?? throw new KeyNotFoundException("Transfer source inventory item was not found.");
        if (source.ReliefHubId != hubId || source.Name != item.Name || source.Category != item.Category
            || source.UnitOfMeasurement != item.UnitOfMeasurement)
            throw new ValidationException("Transfer item does not match the source hub inventory item.");
    }

    private async Task RequireActiveHubAsync(Guid hubId, CancellationToken ct)
    {
        var active = await db.ReliefHubs.AsNoTracking().Where(x => x.Id == hubId).Select(x => (bool?)x.IsActive).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Relief hub was not found.");
        if (!active) throw new InvalidOperationException("Delivery requires an active hub.");
    }

    private async Task<bool> HasActiveAssignmentAsync(Guid deliveryId, CancellationToken ct) =>
        await db.DeliveryAssignments.AnyAsync(x => x.DeliveryId == deliveryId
            && (x.Status == DeliveryAssignmentStatus.Pending || x.Status == DeliveryAssignmentStatus.Accepted), ct);

    private async Task UpdateDeliveryAsync(Guid id, DeliveryStatus expectedStatus, DateTime expectedUpdated,
        DeliveryStatus newStatus, DateTime timestamp, CancellationToken ct, DateTime? pickedUpAtUtc = null,
        DateTime? completedAtUtc = null, bool setCompleted = false)
    {
        timestamp = NormalizeUtc(timestamp, nameof(timestamp));
        if (timestamp <= expectedUpdated)
            throw new ValidationException("State-change timestamps must strictly advance the expected UTC timestamp.");
        var update = db.ReliefDeliveries.Where(x => x.Id == id && x.Status == expectedStatus && x.UpdatedAtUtc == expectedUpdated);
        var count = setCompleted
            ? await update.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, newStatus).SetProperty(x => x.UpdatedAtUtc, timestamp)
                .SetProperty(x => x.CompletedAtUtc, completedAtUtc), ct)
            : pickedUpAtUtc.HasValue
                ? await update.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, newStatus).SetProperty(x => x.UpdatedAtUtc, timestamp)
                    .SetProperty(x => x.PickedUpAtUtc, pickedUpAtUtc), ct)
                : await update.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, newStatus).SetProperty(x => x.UpdatedAtUtc, timestamp), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Delivery status or timestamp changed concurrently.");
        SyncDelivery(id, newStatus, timestamp, pickedUpAtUtc, setCompleted ? completedAtUtc : null, pickedUpAtUtc.HasValue, setCompleted);
    }

    private static bool RouteAllowsActor(DeliveryRouteType route, DeliveryActorType actor) => route switch
    {
        DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter => actor is DeliveryActorType.Donor or DeliveryActorType.Volunteer,
        DeliveryRouteType.HubToHub => actor == DeliveryActorType.AuthorizedHubStaff,
        DeliveryRouteType.HubToShelter => actor == DeliveryActorType.Volunteer,
        _ => false
    };

    private static void ValidateNewAggregate(ReliefDelivery d)
    {
        RequireId(d.Id, nameof(d.Id)); RequireId(d.CreatedByActorUserId, nameof(d.CreatedByActorUserId));
        if (!Enum.IsDefined(d.RouteType) || !Enum.IsDefined(d.Status)) throw new ValidationException("Invalid delivery route or status.");
        d.CreatedAtUtc = NormalizeUtc(d.CreatedAtUtc, nameof(d.CreatedAtUtc));
        d.UpdatedAtUtc = NormalizeUtc(d.UpdatedAtUtc, nameof(d.UpdatedAtUtc));
        if (d.CreatedAtUtc != d.UpdatedAtUtc) throw new ValidationException("New delivery timestamps must begin together.");
        if (d.PickedUpAtUtc.HasValue || d.CompletedAtUtc.HasValue) throw new ValidationException("New delivery cannot already be picked up or completed.");
        if (d.Items is null || d.Assignments is null || d.StatusHistory is null || d.Confirmations is null)
            throw new ValidationException("Delivery aggregate collections are required.");
        foreach (var item in d.Items)
        {
            ValidateItem(item);
            if (item.DeliveryId != d.Id || item.PickedUpQuantity != 0 || item.ConfirmedReceivedQuantity != 0)
                throw new ValidationException("New delivery items must be unpicked children of this delivery.");
        }
        if (d.StatusHistory.Count is < 1 or > 2 || d.StatusHistory.Any(h => h.DeliveryId != d.Id))
            throw new ValidationException("New delivery requires its initial status history and optional assignment transition.");
        var initial = d.StatusHistory.OrderBy(x => x.TimestampUtc).First();
        ValidateHistory(initial, d.Id, null, DeliveryStatus.PendingAssignment, d.CreatedByActorUserId, d.CreatedAtUtc);
        if (d.StatusHistory.Count == 2)
        {
            var assigned = d.StatusHistory.Single(h => h.Id != initial.Id);
            ValidateHistory(assigned, d.Id, DeliveryStatus.PendingAssignment, DeliveryStatus.Assigned,
                d.CreatedByActorUserId, d.CreatedAtUtc);
        }
        if (d.Confirmations.Count != 0) throw new ValidationException("New delivery cannot contain receipt confirmations.");
    }

    private static void ValidateItem(DeliveryItem item)
    {
        if (item is null) throw new ValidationException("Delivery item cannot be null.");
        RequireId(item.Id, nameof(item.Id)); RequireId(item.DeliveryId, nameof(item.DeliveryId));
        if (item.DonationItemId == Guid.Empty || item.InventoryItemId == Guid.Empty || item.InventoryAllocationId == Guid.Empty)
            throw new ValidationException("Optional delivery item references cannot be empty GUIDs.");
        if (!Enum.IsDefined(item.Category) || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 120
            || string.IsNullOrWhiteSpace(item.UnitOfMeasurement) || item.UnitOfMeasurement.Length > 40)
            throw new ValidationException("Delivery item catalog values are invalid.");
        if (item.PlannedQuantity <= 0 || item.PlannedQuantity > 1_000_000m || item.PickedUpQuantity < 0
            || item.PickedUpQuantity > item.PlannedQuantity || item.ConfirmedReceivedQuantity < 0
            || item.ConfirmedReceivedQuantity > item.PickedUpQuantity)
            throw new ValidationException("Delivery item quantities are invalid.");
    }

    private static bool SameItemIdentity(DeliveryItem a, DeliveryItem b) => a.DonationItemId == b.DonationItemId
        && a.InventoryItemId == b.InventoryItemId && a.InventoryAllocationId == b.InventoryAllocationId
        && a.Name == b.Name && a.Category == b.Category && a.UnitOfMeasurement == b.UnitOfMeasurement;

    private static void ValidateAssignment(DeliveryAssignment a)
    {
        RequireId(a.Id, nameof(a.Id)); RequireId(a.DeliveryId, nameof(a.DeliveryId));
        RequireId(a.AssignedActorUserId, nameof(a.AssignedActorUserId)); RequireId(a.AssignedByUserId, nameof(a.AssignedByUserId));
        if (!Enum.IsDefined(a.ActorType) || !Enum.IsDefined(a.Status)) throw new ValidationException("Invalid assignment actor type or status.");
        a.AssignedAtUtc = NormalizeUtc(a.AssignedAtUtc, nameof(a.AssignedAtUtc));
        if (a.RespondedAtUtc.HasValue)
        {
            a.RespondedAtUtc = NormalizeUtc(a.RespondedAtUtc.Value, nameof(a.RespondedAtUtc));
            if (a.RespondedAtUtc < a.AssignedAtUtc) throw new ValidationException("Assignment response precedes assignment.");
        }
        if (a.RejectionReason is { Length: > 1000 }) throw new ValidationException("Rejection reason exceeds 1,000 characters.");
        if (a.RejectionReason is not null) a.RejectionReason = RequireReason(a.RejectionReason);
    }

    private static void ValidateHistory(DeliveryStatusHistory h, Guid deliveryId, DeliveryStatus? previous,
        DeliveryStatus next, Guid actor, DateTime timestamp)
    {
        RequireId(h.Id, nameof(h.Id)); RequireId(h.DeliveryId, nameof(h.DeliveryId)); RequireId(h.ActorUserId, nameof(h.ActorUserId));
        timestamp = NormalizeUtc(timestamp, nameof(timestamp));
        if (h.DeliveryId != deliveryId || h.PreviousStatus != previous || h.NewStatus != next
            || h.ActorUserId != actor || NormalizeUtc(h.TimestampUtc, nameof(h.TimestampUtc)) != timestamp
            || !Enum.IsDefined(next) || previous.HasValue && !Enum.IsDefined(previous.Value))
            throw new ValidationException("Delivery status history does not match the requested state transition.");
        if (h.Reason is { Length: > 1000 }) throw new ValidationException("Status history reason exceeds 1,000 characters.");
    }

    private static void ValidateExpected(DeliveryStatus status, DateTime timestamp)
    {
        if (!Enum.IsDefined(status)) throw new ValidationException("Invalid expected delivery status.");
        ValidateUtc(timestamp, nameof(timestamp));
    }

    private static DateTime NormalizeUtc(DateTime value, string name)
    {
        if (value.Kind != DateTimeKind.Utc) throw new ValidationException($"{name} must be UTC.");
        if (value.Ticks % 10 != 0) throw new ValidationException($"{name} must match PostgreSQL microsecond precision.");
        return value;
    }

    private static void ValidateUtc(DateTime value, string name)
    {
        if (value.Kind != DateTimeKind.Utc || value.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException($"{name} must be UTC and match PostgreSQL microsecond precision.");
    }

    private static DateTime ReadUtc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static string RequireReason(string reason)
    {
        var result = reason.Trim();
        if (result.Length == 0 || result.Length > 1000) throw new ValidationException("Reason must be nonblank and at most 1,000 characters.");
        return result;
    }

    private static void RequireId(Guid id, string name)
    {
        if (id == Guid.Empty) throw new ValidationException($"{name} must be a nonempty GUID.");
    }

    private static void Normalize(ReliefDelivery d)
    {
        d.CreatedAtUtc = ReadUtc(d.CreatedAtUtc); d.UpdatedAtUtc = ReadUtc(d.UpdatedAtUtc);
        if (d.PickedUpAtUtc.HasValue) d.PickedUpAtUtc = ReadUtc(d.PickedUpAtUtc.Value);
        if (d.CompletedAtUtc.HasValue) d.CompletedAtUtc = ReadUtc(d.CompletedAtUtc.Value);
        foreach (var a in d.Assignments) Normalize(a);
        foreach (var c in d.Confirmations) Normalize(c);
        foreach (var h in d.StatusHistory) h.TimestampUtc = ReadUtc(h.TimestampUtc);
    }

    private static void Normalize(DeliveryAssignment a)
    {
        a.AssignedAtUtc = ReadUtc(a.AssignedAtUtc);
        if (a.RespondedAtUtc.HasValue) a.RespondedAtUtc = ReadUtc(a.RespondedAtUtc.Value);
    }

    private static void Normalize(DeliveryConfirmation c) => c.ConfirmedAtUtc = ReadUtc(c.ConfirmedAtUtc);

    private void SyncDelivery(Guid id, DeliveryStatus status, DateTime updatedAt, DateTime? pickedAt,
        DateTime? completedAt, bool syncPickup, bool syncCompleted)
    {
        var entity = db.ReliefDeliveries.Local.SingleOrDefault(x => x.Id == id);
        if (entity is null) return;
        Sync(db.Entry(entity).Property(x => x.Status), status);
        Sync(db.Entry(entity).Property(x => x.UpdatedAtUtc), updatedAt);
        if (syncPickup) Sync(db.Entry(entity).Property(x => x.PickedUpAtUtc), pickedAt);
        if (syncCompleted) Sync(db.Entry(entity).Property(x => x.CompletedAtUtc), completedAt);
    }

    private void SyncAssignment(DeliveryAssignment proposed)
    {
        var entity = db.DeliveryAssignments.Local.SingleOrDefault(x => x.Id == proposed.Id);
        if (entity is null) return;
        Sync(db.Entry(entity).Property(x => x.Status), proposed.Status);
        Sync(db.Entry(entity).Property(x => x.RespondedAtUtc), proposed.RespondedAtUtc);
        Sync(db.Entry(entity).Property(x => x.RejectionReason), proposed.RejectionReason);
    }

    private static void Sync<TEntity, TProperty>(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<TEntity, TProperty> p,
        TProperty value) where TEntity : class
    {
        p.CurrentValue = value; p.OriginalValue = value; p.IsModified = false;
    }
}
