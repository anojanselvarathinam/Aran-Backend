using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Persistence-independent delivery rules. Public operations are deferred until authorization and persistence exist.</summary>
public sealed class DeliveryService : IDeliveryService
{
    public Task<DeliveryResponse> AdminCreateDeliveryAsync(CreateDeliveryRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) => throw Deferred("Creation requires trusted admin authorization and durable persistence.");
    public Task<IReadOnlyList<DeliveryResponse>> GetMyDeliveriesAsync(Guid trustedActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Listing requires trusted identity resolution and durable persistence.");
    public Task<DeliveryResponse> GetDeliveryByIdAsync(Guid deliveryId, Guid trustedActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Retrieval requires trusted authorization and durable persistence.");
    public Task<DeliveryResponse> RespondToAssignmentAsync(Guid deliveryId, DeliveryAcceptanceRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Assignment response requires trusted actor verification and durable persistence.");
    public Task<DeliveryResponse> ConfirmPickupAsync(Guid deliveryId, DeliveryPickupRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Pickup requires trusted actor verification and durable persistence.");
    public Task<DeliveryResponse> UpdateDeliveryStatusAsync(Guid deliveryId, UpdateDeliveryStatusRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Status update requires trusted authorization and durable persistence.");
    public Task<DeliveryResponse> ConfirmDeliveryReceiptAsync(Guid deliveryId, ConfirmDeliveryRequest request, Guid trustedReceivingActorUserId, CancellationToken cancellationToken = default) => throw Deferred("Confirmation requires destination authorization and atomic durable persistence.");

    internal static ReliefDelivery BuildDelivery(CreateDeliveryRequest request, DeliverySourceSnapshot sources, Guid trustedCreatorId, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sources);
        Validate(request);
        EnsureActor(trustedCreatorId);
        var now = Utc(utcNow);
        ValidateNested(request.Items, nameof(request.Items));
        var items = ResolveItems(request, sources);
        VerifyRoute(request, sources, items);
        VerifyAssignee(request, sources);
        var delivery = new ReliefDelivery
        {
            Id = Guid.NewGuid(), RouteType = request.RouteType!.Value, DonationId = request.DonationId,
            InventoryTransferId = request.InventoryTransferId, ReliefRequestId = request.ReliefRequestId,
            SourceReliefHubId = request.SourceReliefHubId, DestinationReliefHubId = request.DestinationReliefHubId,
            DestinationShelterId = request.DestinationShelterId, Status = DeliveryStatus.PendingAssignment,
            CreatedByActorUserId = trustedCreatorId, CreatedAtUtc = now, UpdatedAtUtc = now,
            Items = items.Select(item => { item.DeliveryId = Guid.Empty; return item; }).ToList()
        };
        delivery.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, NewStatus = DeliveryStatus.PendingAssignment, ActorUserId = trustedCreatorId, TimestampUtc = now });
        foreach (var item in delivery.Items) item.DeliveryId = delivery.Id;
        if (request.IntendedAssigneeUserId.HasValue)
        {
            delivery.Status = DeliveryStatus.Assigned;
            delivery.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, PreviousStatus = DeliveryStatus.PendingAssignment, NewStatus = DeliveryStatus.Assigned, ActorUserId = trustedCreatorId, TimestampUtc = now });
        }
        if (request.IntendedAssigneeUserId.HasValue)
            delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = request.IntendedAssigneeUserId.Value, ActorType = request.IntendedAssigneeType!.Value, AssignedByUserId = trustedCreatorId, Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = now });
        return delivery;
    }

    internal static void RespondAssignment(ReliefDelivery delivery, Guid assignmentId, DeliveryAcceptanceRequest request, TrustedAssignmentActor verification, DateTime? utcNow = null)
    {
        Validate(request); var now = Utc(utcNow); var actorId = verification.ActorId;
        EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || verification.AssignmentId != assignmentId || !verification.RouteEligible) throw new UnauthorizedAccessException("Trusted assignment verification does not match delivery, actor, and route.");
        if (delivery.Status != DeliveryStatus.Assigned) throw new InvalidOperationException("Assignment may only be answered while the delivery is Assigned.");
        var assignment = delivery.Assignments.SingleOrDefault(a => a.Id == assignmentId && a.AssignedActorUserId == actorId) ?? throw new UnauthorizedAccessException("Only the assigned actor may respond.");
        if (assignment.DeliveryId != delivery.Id) throw new UnauthorizedAccessException("Assignment is not part of this delivery.");
        if (assignment.Status != DeliveryAssignmentStatus.Pending) throw new InvalidOperationException("Assignment is no longer pending.");
        assignment.Status = request.Accept!.Value ? DeliveryAssignmentStatus.Accepted : DeliveryAssignmentStatus.Rejected;
        assignment.RejectionReason = request.Accept.Value ? null : request.RejectionReason!.Trim(); assignment.RespondedAtUtc = now;
        if (request.Accept.Value) ChangeStatus(delivery, DeliveryStatus.Accepted, actorId, null, now);
        else ChangeStatus(delivery, DeliveryStatus.PendingAssignment, actorId, assignment.RejectionReason, now);
    }

    internal static void ConfirmPickup(ReliefDelivery delivery, DeliveryPickupRequest request, TrustedAssignmentActor verification, DateTime? utcNow = null)
    {
        Validate(request); ValidateNested(request.Items, nameof(request.Items)); var now = Utc(utcNow); var actorId = verification.ActorId;
        EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || !verification.RouteEligible || !delivery.Assignments.Any(a => a.Id == verification.AssignmentId && a.AssignedActorUserId == actorId && a.Status == DeliveryAssignmentStatus.Accepted)) throw new UnauthorizedAccessException("An accepted verified assignment for this delivery is required.");
        if (!delivery.Assignments.Any(a => a.Id == verification.AssignmentId && a.DeliveryId == delivery.Id)) throw new UnauthorizedAccessException("Accepted assignment does not belong to this delivery.");
        if (delivery.Status != DeliveryStatus.Accepted) throw new InvalidOperationException("Pickup is only allowed after assignment acceptance.");
        if (delivery.PickedUpAtUtc.HasValue || delivery.Items.Any(i => i.PickedUpQuantity != 0)) throw new InvalidOperationException("Pickup has already been recorded.");
        if (delivery.Items.Any(i => i.ConfirmedReceivedQuantity != 0)) throw new InvalidOperationException("Pickup cannot proceed when received quantities have already been recorded.");
        var entries = request.Items!;
        if (entries.Select(i => i.DeliveryItemId).Distinct().Count() != entries.Count) throw new ValidationException("Duplicate pickup item.");
        var updates = entries.Select(entry => (Item: delivery.Items.SingleOrDefault(i => i.Id == entry.DeliveryItemId) ?? throw new ValidationException("Unknown delivery item."), Qty: entry.PickedUpQuantity)).ToList();
        if (delivery.Items.Any(i => i.DeliveryId != delivery.Id || i.PlannedQuantity <= 0 || i.PickedUpQuantity < 0 || i.ConfirmedReceivedQuantity < 0) || updates.Any(x => x.Qty > x.Item.PlannedQuantity)) throw new ValidationException("Invalid delivery item relationship or quantity.");
        foreach (var update in updates) update.Item.PickedUpQuantity = update.Qty;
        delivery.PickedUpAtUtc = now; ChangeStatus(delivery, DeliveryStatus.PickedUp, actorId, null, now);
    }

    internal static void AdvanceStatus(ReliefDelivery delivery, UpdateDeliveryStatusRequest request, TrustedDeliveryActor verification, DateTime? utcNow = null)
    {
        Validate(request); var now = Utc(utcNow); var actorId = verification.ActorId; EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || !verification.Authorized) throw new UnauthorizedAccessException("Actor is not authorized for this delivery.");
        if (delivery.Status is DeliveryStatus.Delivered or DeliveryStatus.PartiallyDelivered or DeliveryStatus.Cancelled)
            throw new InvalidOperationException("Terminal deliveries cannot return to active states.");
        var expected = delivery.Status switch { DeliveryStatus.PickedUp => DeliveryStatus.InTransit, DeliveryStatus.InTransit => DeliveryStatus.AwaitingConfirmation, _ => (DeliveryStatus?)null };
        if (!expected.HasValue || expected.Value != request.Status) throw new InvalidOperationException("Requested status transition is not allowed.");
        ChangeStatus(delivery, expected.Value, actorId, Normalize(request.Reason), now);
    }

    internal static DeliveryConfirmationPlan PlanConfirmation(ReliefDelivery delivery, ConfirmDeliveryRequest request, TrustedReceivingActor verification, IEnumerable<DeliveryConfirmation> knownConfirmations, DateTime? utcNow = null)
    {
        Validate(request); ValidateNested(request.Items, nameof(request.Items)); var now = Utc(utcNow); var receivingActorId = verification.ActorId; EnsureActor(receivingActorId);
        if (delivery.Status != DeliveryStatus.AwaitingConfirmation) throw new InvalidOperationException("Delivery is not awaiting confirmation.");
        var expectedDestination = delivery.RouteType switch
        {
            DeliveryRouteType.DonorToHub or DeliveryRouteType.HubToHub => (Id: delivery.DestinationReliefHubId, Type: DeliveryDestinationType.ReliefHub),
            DeliveryRouteType.DonorToShelter or DeliveryRouteType.HubToShelter => (Id: delivery.DestinationShelterId, Type: DeliveryDestinationType.Shelter),
            _ => (Id: (Guid?)null, Type: (DeliveryDestinationType?)null)
        };
        if (!expectedDestination.Id.HasValue || !expectedDestination.Type.HasValue || verification.DeliveryId != delivery.Id || !verification.DestinationVerified || verification.DestinationId != expectedDestination.Id.Value || verification.DestinationType != expectedDestination.Type.Value)
            throw new UnauthorizedAccessException("Receiving actor is not verified for the exact destination ID and type.");
        if (string.IsNullOrWhiteSpace(request.ConfirmationOperationReference) || request.ConfirmationOperationReference.Length > 128)
            throw new ValidationException("A nonblank confirmation reference of at most 128 characters is required.");
        var reference = request.ConfirmationOperationReference.Trim();
        var known = knownConfirmations.ToList();
        if (known.Any(c => c.DeliveryId == delivery.Id && string.Equals(c.ConfirmationOperationReference.Trim(), reference, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Confirmation reference already exists.");
        if (delivery.Confirmations.Any(c => c.DeliveryId == delivery.Id) || known.Any(c => c.DeliveryId == delivery.Id)) throw new InvalidOperationException("Ordinary final confirmation has already been recorded; discrepancy resolution is deferred.");
        var entries = request.Items!;
        var byId = entries.ToDictionary(i => i.DeliveryItemId!.Value);
        if (delivery.Items.Count == 0 || !delivery.Items.Any(item => item.PickedUpQuantity > 0)) throw new ValidationException("At least one picked-up item is required for confirmation.");
        if (delivery.Items.Any(item => item.PickedUpQuantity > 0 && !byId.ContainsKey(item.Id)) || entries.Any(e => !delivery.Items.Any(i => i.Id == e.DeliveryItemId && i.PickedUpQuantity > 0))) throw new ValidationException("Confirmation must account for every picked-up item and no unpicked or unrelated items.");
        if (delivery.Items.Any(i => i.DeliveryId != delivery.Id || i.PlannedQuantity <= 0 || i.PickedUpQuantity < 0 || i.ConfirmedReceivedQuantity != 0 || i.PickedUpQuantity > i.PlannedQuantity)) throw new ValidationException("Ordinary first confirmation requires consistent items with zero existing received quantities.");
        if (known.Any(c => c.DeliveryId != delivery.Id || c.ConfirmedReceivedQuantity < 0 || c.MissingQuantity < 0 || !delivery.Items.Any(i => i.Id == c.DeliveryItemId && i.DeliveryId == c.DeliveryId) || c.ConfirmedReceivedQuantity + c.MissingQuantity != delivery.Items.Single(i => i.Id == c.DeliveryItemId).PickedUpQuantity)) throw new ValidationException("Prior confirmation records are invalid or inconsistent.");
        var plans = delivery.Items.Where(i => i.PickedUpQuantity > 0).Select(item =>
        {
            var quantity = byId[item.Id].ConfirmedReceivedQuantity!.Value;
            if (quantity > item.PickedUpQuantity) throw new ValidationException("Received quantity exceeds picked-up quantity.");
            return new DeliveryConfirmation { Id = Guid.NewGuid(), DeliveryId = delivery.Id, DeliveryItemId = item.Id, ConfirmedReceivedQuantity = quantity, MissingQuantity = item.PickedUpQuantity - quantity, ConfirmingActorUserId = receivingActorId, ConfirmationOperationReference = reference, DiscrepancyNotes = string.IsNullOrWhiteSpace(request.DiscrepancyNotes) ? null : request.DiscrepancyNotes.Trim(), ConfirmedAtUtc = now };
        }).ToList();
        var totals = delivery.Items.ToDictionary(i => i.Id, i => checked(i.ConfirmedReceivedQuantity + plans.Where(p => p.DeliveryItemId == i.Id).Sum(p => p.ConfirmedReceivedQuantity)));
        var anyReceived = plans.Any(p => p.ConfirmedReceivedQuantity > 0);
        var allPlannedReceived = delivery.Items.All(i => totals[i.Id] == i.PlannedQuantity);
        var nextStatus = !anyReceived ? DeliveryStatus.AwaitingConfirmation : allPlannedReceived ? DeliveryStatus.Delivered : DeliveryStatus.PartiallyDelivered;
        var history = new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, PreviousStatus = delivery.Status, NewStatus = nextStatus, ActorUserId = receivingActorId, Reason = Normalize(request.DiscrepancyNotes), TimestampUtc = now };
        return new DeliveryConfirmationPlan(
    plans, totals, nextStatus, history,
    nextStatus is DeliveryStatus.Delivered
        or DeliveryStatus.PartiallyDelivered
        ? now : null);
         }

    internal static DeliveryResponse ToResponse(ReliefDelivery delivery) => new()
    {
        Id = delivery.Id, RouteType = delivery.RouteType, DonationId = delivery.DonationId, InventoryTransferId = delivery.InventoryTransferId,
        ReliefRequestId = delivery.ReliefRequestId, SourceReliefHubId = delivery.SourceReliefHubId, DestinationReliefHubId = delivery.DestinationReliefHubId,
        DestinationShelterId = delivery.DestinationShelterId, Status = delivery.Status, CreatedAtUtc = delivery.CreatedAtUtc, UpdatedAtUtc = delivery.UpdatedAtUtc,
        PickedUpAtUtc = delivery.PickedUpAtUtc, CompletedAtUtc = delivery.CompletedAtUtc,
        Items = delivery.Items.Select(i => new DeliveryItemResponse { Id = i.Id, DonationItemId = i.DonationItemId, InventoryItemId = i.InventoryItemId, InventoryAllocationId = i.InventoryAllocationId, Name = i.Name, Category = i.Category, UnitOfMeasurement = i.UnitOfMeasurement, PlannedQuantity = i.PlannedQuantity, PickedUpQuantity = i.PickedUpQuantity, ConfirmedReceivedQuantity = i.ConfirmedReceivedQuantity }).ToList(),
        Assignments = delivery.Assignments.Select(a => new DeliveryAssignmentResponse { Id = a.Id, ActorType = a.ActorType, Status = a.Status, AssignedAtUtc = a.AssignedAtUtc, RespondedAtUtc = a.RespondedAtUtc }).ToList(),
        StatusHistory = delivery.StatusHistory.Select(h => new DeliveryStatusHistoryResponse { PreviousStatus = h.PreviousStatus, NewStatus = h.NewStatus, TimestampUtc = h.TimestampUtc }).ToList(),
        Confirmations = delivery.Confirmations.Select(c => new DeliveryConfirmationResponse { Id = c.Id, DeliveryItemId = c.DeliveryItemId, ConfirmedReceivedQuantity = c.ConfirmedReceivedQuantity, MissingQuantity = c.MissingQuantity, ConfirmedAtUtc = c.ConfirmedAtUtc }).ToList()
    };

    private static List<DeliveryItem> ResolveItems(CreateDeliveryRequest request, DeliverySourceSnapshot sources) => request.Items!.Select(input =>
    {
        var source = sources.Resolve(input) ?? throw new ValidationException("Delivery item source was not found in its route-specific trusted records.");
        if (input.PlannedQuantity > source.RemainingQuantity) throw new ValidationException("Planned quantity exceeds trusted remaining source quantity.");
        return new DeliveryItem { Id = Guid.NewGuid(), DonationItemId = input.DonationItemId, InventoryItemId = input.InventoryItemId, InventoryAllocationId = input.InventoryAllocationId, Name = source.Name, Category = source.Category, UnitOfMeasurement = source.Unit, PlannedQuantity = input.PlannedQuantity };
    }).ToList();

    private static void VerifyRoute(CreateDeliveryRequest r, DeliverySourceSnapshot s, List<DeliveryItem> items)
    {
        if (r.RouteType == DeliveryRouteType.DonorToHub || r.RouteType == DeliveryRouteType.DonorToShelter)
        {
            if (r.DonationId is not Guid donationId || donationId == Guid.Empty || s.Donation is null || s.Donation.Id != donationId || s.Donation.Status != DonationStatus.Accepted)
                throw new ValidationException("A nonempty matching accepted donation is required.");
        }
        if (r.RouteType == DeliveryRouteType.HubToHub)
        {
            var transfer = s.Transfer;
            if (items.Count != 1 || items[0].InventoryItemId is not Guid sourceItemId || transfer is null || transfer.Id != r.InventoryTransferId || transfer.Status != InventoryTransferStatus.Pending || transfer.SourceReliefHubId != r.SourceReliefHubId || transfer.DestinationReliefHubId != r.DestinationReliefHubId || transfer.SourceInventoryItemId != sourceItemId || transfer.TransferQuantity <= 0 || s.TransferQuantityAlreadyDelivered < 0 || s.TransferQuantityAlreadyDelivered > transfer.TransferQuantity || items[0].PlannedQuantity > transfer.TransferQuantity - s.TransferQuantityAlreadyDelivered)
                throw new ValidationException("A matching pending transfer with sufficient remaining quantity and verified hubs/item is required.");
        }
        if (r.RouteType == DeliveryRouteType.HubToShelter && items.Any(i => !s.Allocations.TryGetValue(i.InventoryAllocationId!.Value, out var a) || a.Status != InventoryAllocationStatus.Allocated || a.InventoryItemId != i.InventoryItemId || a.ReliefRequestId != r.ReliefRequestId || a.SourceReliefHubId != r.SourceReliefHubId || i.PlannedQuantity > a.RemainingQuantity)) throw new ValidationException("Matching approved allocation records are required.");
        if (items.Any(i => (r.RouteType is DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter) && (!s.DonationItems.TryGetValue(i.DonationItemId!.Value, out var source) || source.DonationId != r.DonationId))) throw new ValidationException("Donation items must belong to the specified donation.");
        if (r.RouteType is DeliveryRouteType.HubToHub or DeliveryRouteType.HubToShelter && !s.VerifiedHubs.Any(h => h.HubId == r.SourceReliefHubId && h.IsEligible)) throw new ValidationException("Source hub is not verified active.");
        if (r.DestinationReliefHubId is Guid destinationHubId && !s.VerifiedHubs.Any(h => h.HubId == destinationHubId && h.IsEligible)) throw new ValidationException("Destination hub is not verified active.");
        if (r.DestinationShelterId is Guid shelterId && !s.VerifiedShelters.Any(shelter => shelter.ShelterId == shelterId && shelter.IsEligible)) throw new ValidationException("Destination shelter is not verified eligible.");
    }

    internal static void Assign(ReliefDelivery delivery, Guid actorId, DeliveryActorType actorType, Guid assignedBy, TrustedAssignee verification, DateTime? utcNow = null)
    {
        var now = Utc(utcNow); EnsureActor(actorId); EnsureActor(assignedBy);
        if (delivery.Status != DeliveryStatus.PendingAssignment) throw new InvalidOperationException("Assignment is allowed only while PendingAssignment.");
        if (verification.ActorId != actorId || verification.DeliveryId != delivery.Id || verification.ActorType != actorType || !verification.RouteEligible) throw new UnauthorizedAccessException("Assignee is not verified for this delivery route.");
        var allowedType = delivery.RouteType switch
        {
            DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter => actorType is DeliveryActorType.Donor or DeliveryActorType.Volunteer,
            DeliveryRouteType.HubToHub => actorType == DeliveryActorType.AuthorizedHubStaff,
            DeliveryRouteType.HubToShelter => actorType == DeliveryActorType.Volunteer,
            _ => false
        };
        if (!allowedType) throw new UnauthorizedAccessException("Actor type is not permitted for this route.");
        if (actorType == DeliveryActorType.Donor &&
            (delivery.DonationId is not Guid deliveryDonationId || deliveryDonationId == Guid.Empty ||
             verification.DonationId is not Guid verifiedDonationId || verifiedDonationId == Guid.Empty ||
             verification.DonationOwnerId is not Guid verifiedOwnerId || verifiedOwnerId == Guid.Empty ||
             verifiedDonationId != deliveryDonationId || verifiedOwnerId != actorId))
            throw new UnauthorizedAccessException("Donor reassignment requires verified ownership of this delivery's donation.");
        if (delivery.Assignments.Any(a => a.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted)) throw new InvalidOperationException("An active assignment already exists.");
        delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = actorId, ActorType = actorType, AssignedByUserId = assignedBy, Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = now });
        ChangeStatus(delivery, DeliveryStatus.Assigned, assignedBy, null, now);
    }

    private static void ChangeStatus(ReliefDelivery d, DeliveryStatus status, Guid actor, string? reason, DateTime now) { var prior = d.Status; d.Status = status; d.UpdatedAtUtc = now; d.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = d.Id, PreviousStatus = prior, NewStatus = status, ActorUserId = actor, Reason = reason, TimestampUtc = now }); }
    private static void Validate(object value) { var errors = new List<ValidationResult>(); if (!Validator.TryValidateObject(value, new ValidationContext(value), errors, true)) throw new ValidationException(string.Join(" ", errors.Select(e => e.ErrorMessage))); }
    private static void ValidateNested<T>(IEnumerable<T>? items, string member) where T : class { if (items is null) throw new ValidationException($"{member} is required."); foreach (var item in items) { if (item is null) throw new ValidationException($"{member} cannot contain null entries."); Validate(item); } }
    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static void VerifyAssignee(CreateDeliveryRequest request, DeliverySourceSnapshot sources)
    {
        if (!request.IntendedAssigneeUserId.HasValue) return;
        var actorId = request.IntendedAssigneeUserId.Value;
        var type = request.IntendedAssigneeType!.Value;
        if (type == DeliveryActorType.Donor && (request.DonationId is not Guid donationId || sources.Donation?.Id != donationId || sources.Donation.DonorUserId != actorId))
            throw new UnauthorizedAccessException("Donor assignee must own the donation.");
        if (!sources.VerifiedAssignees.Contains((actorId, type, request.RouteType!.Value)))
            throw new UnauthorizedAccessException("Intended assignee is not verified for this route.");
    }
    private static DateTime Utc(DateTime? t) { var value = t ?? DateTime.UtcNow; return value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Timestamp must be UTC."); }
    private static void EnsureActor(Guid id) { if (id == Guid.Empty) throw new ArgumentException("Trusted actor ID required."); }
    private static InvalidOperationException Deferred(string message) => new(message);
}

internal sealed record TrustedDeliveryItemSource(
    string Name,
    DonationCategory Category,
    string Unit,
    decimal RemainingQuantity,
    Guid? DonationId = null);
internal sealed record TrustedHubVerification(Guid HubId, bool IsEligible);
internal sealed record TrustedShelterVerification(Guid ShelterId, bool IsEligible);
internal sealed record TrustedAllocation(Guid InventoryItemId, Guid SourceReliefHubId, Guid ReliefRequestId, InventoryAllocationStatus Status, decimal RemainingQuantity);
internal sealed record TrustedAssignmentActor(Guid ActorId, Guid DeliveryId, Guid AssignmentId, bool RouteEligible);
internal sealed record TrustedDeliveryActor(Guid ActorId, Guid DeliveryId, bool Authorized);
internal sealed record TrustedReceivingActor(Guid ActorId, Guid DeliveryId, Guid DestinationId, DeliveryDestinationType DestinationType, bool DestinationVerified);
internal enum DeliveryDestinationType { ReliefHub, Shelter }
internal sealed record TrustedAssignee(Guid ActorId, Guid DeliveryId, DeliveryActorType ActorType, bool RouteEligible, Guid? DonationId = null, Guid? DonationOwnerId = null);
internal sealed record DeliveryConfirmationPlan(
    IReadOnlyList<DeliveryConfirmation> Confirmations,
    IReadOnlyDictionary<Guid, decimal> ResultingReceivedQuantities,
    DeliveryStatus ResultingStatus,
    DeliveryStatusHistory? StatusHistory,
    DateTime? CompletedAtUtc);
    internal sealed class DeliverySourceSnapshot
{
    public Donation? Donation { get; init; }
    public InventoryTransfer? Transfer { get; init; }
    public decimal TransferQuantityAlreadyDelivered { get; init; }
    public IReadOnlyList<TrustedHubVerification> VerifiedHubs { get; init; } = [];
    public IReadOnlyList<TrustedShelterVerification> VerifiedShelters { get; init; } = [];
    public IReadOnlySet<(Guid, DeliveryActorType, DeliveryRouteType)> VerifiedAssignees { get; init; } = new HashSet<(Guid, DeliveryActorType, DeliveryRouteType)>();
    public IReadOnlyDictionary<Guid, TrustedAllocation> Allocations { get; init; } = new Dictionary<Guid, TrustedAllocation>();
    public IReadOnlySet<Guid> ApprovedAllocationIds { get; init; } = new HashSet<Guid>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> DonationItems { get; init; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> InventoryItems { get; init; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> AllocationItems { get; init; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public TrustedDeliveryItemSource? Resolve(CreateDeliveryItemRequest item) => item.DonationItemId is Guid d ? DonationItems.GetValueOrDefault(d) : item.InventoryAllocationId is Guid a ? AllocationItems.GetValueOrDefault(a) : item.InventoryItemId is Guid i ? InventoryItems.GetValueOrDefault(i) : null;
}
