using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

public class CreateDeliveryRequest : IValidatableObject
{
    [Required, EnumDataType(typeof(DeliveryRouteType))]
    public DeliveryRouteType? RouteType { get; set; }

    [NonEmptyGuid] public Guid? DonationId { get; set; }
    [NonEmptyGuid] public Guid? InventoryTransferId { get; set; }
    [NonEmptyGuid] public Guid? ReliefRequestId { get; set; }
    [NonEmptyGuid] public Guid? SourceReliefHubId { get; set; }
    [NonEmptyGuid] public Guid? DestinationReliefHubId { get; set; }
    [NonEmptyGuid] public Guid? DestinationShelterId { get; set; }
    [NonEmptyGuid] public Guid? IntendedAssigneeUserId { get; set; }
    public DeliveryActorType? IntendedAssigneeType { get; set; }

    [Required, MinLength(1)]
    public List<CreateDeliveryItemRequest>? Items { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Items is null) yield return new ValidationResult("Delivery items are required.", [nameof(Items)]);
        var items = Items ?? [];
        if (items.Count == 0) yield return new ValidationResult("At least one delivery item is required.", [nameof(Items)]);
        foreach (var (name, id) in References())
            if (id == Guid.Empty) yield return new ValidationResult($"{name} cannot be an empty GUID.", [name]);

        if (IntendedAssigneeType.HasValue && !Enum.IsDefined(IntendedAssigneeType.Value))
            yield return new ValidationResult("Assignee type is undefined.", [nameof(IntendedAssigneeType)]);

        if (items.Any(item => item is null))
            yield return new ValidationResult("Delivery items cannot contain null entries.", [nameof(Items)]);

        if (IntendedAssigneeUserId.HasValue != IntendedAssigneeType.HasValue)
            yield return new ValidationResult("Assignee ID and actor type must be supplied together.", [nameof(IntendedAssigneeUserId), nameof(IntendedAssigneeType)]);

        if (!RouteType.HasValue || !Enum.IsDefined(RouteType.Value)) yield break;
        var hasDonation = DonationId.HasValue;
        var hasTransfer = InventoryTransferId.HasValue;
        var hasRequest = ReliefRequestId.HasValue;
        var hasSourceHub = SourceReliefHubId.HasValue;
        var hasDestinationHub = DestinationReliefHubId.HasValue;
        var hasShelter = DestinationShelterId.HasValue;
        var valid = RouteType.Value switch
        {
            DeliveryRouteType.DonorToHub => hasDonation && !hasTransfer && !hasRequest && !hasSourceHub && hasDestinationHub && !hasShelter,
            DeliveryRouteType.DonorToShelter => hasDonation && !hasTransfer && !hasRequest && !hasSourceHub && !hasDestinationHub && hasShelter,
            DeliveryRouteType.HubToHub => !hasDonation && hasTransfer && !hasRequest && hasSourceHub && hasDestinationHub && !hasShelter,
            DeliveryRouteType.HubToShelter => !hasDonation && !hasTransfer && hasRequest && hasSourceHub && !hasDestinationHub && hasShelter,
            _ => false
        };
        if (!valid) yield return new ValidationResult("References do not match the selected delivery route.", References().Select(reference => reference.Name));
        var expectedActor = RouteType.Value switch
        {
            DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter => new[] { DeliveryActorType.Donor, DeliveryActorType.Volunteer },
            DeliveryRouteType.HubToHub => new[] { DeliveryActorType.AuthorizedHubStaff },
            DeliveryRouteType.HubToShelter => new[] { DeliveryActorType.Volunteer },
            _ => []
        };
        if (IntendedAssigneeType.HasValue && !expectedActor.Contains(IntendedAssigneeType.Value))
            yield return new ValidationResult("Assignee type is not allowed for this route.", [nameof(IntendedAssigneeType)]);
        foreach (var item in items.Where(item => item is not null))
        {
            var validItem = RouteType.Value switch
            {
                DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter => item.DonationItemId.HasValue && !item.InventoryItemId.HasValue && !item.InventoryAllocationId.HasValue,
                DeliveryRouteType.HubToHub => !item.DonationItemId.HasValue && item.InventoryItemId.HasValue && !item.InventoryAllocationId.HasValue,
                DeliveryRouteType.HubToShelter => !item.DonationItemId.HasValue && item.InventoryItemId.HasValue && item.InventoryAllocationId.HasValue,
                _ => false
            };
            if (!validItem) yield return new ValidationResult("Item references do not match the selected delivery route.", [nameof(Items)]);
        }
        var duplicate = RouteType.Value == DeliveryRouteType.HubToShelter
            ? items.Where(item => item is not null).Select(item => item.InventoryAllocationId).Where(id => id.HasValue).GroupBy(id => id).Any(group => group.Count() > 1)
            : items.Where(item => item is not null).SelectMany(item => item.SourceReferences()).GroupBy(id => id).Any(group => group.Count() > 1);
        if (duplicate) yield return new ValidationResult("Duplicate source references are not allowed.", [nameof(Items)]);
        if (SourceReliefHubId.HasValue && DestinationReliefHubId.HasValue && SourceReliefHubId == DestinationReliefHubId)
            yield return new ValidationResult("Source and destination hubs must differ.", [nameof(SourceReliefHubId), nameof(DestinationReliefHubId)]);
    }

    private IEnumerable<(string Name, Guid? Id)> References()
    {
        yield return (nameof(DonationId), DonationId);
        yield return (nameof(InventoryTransferId), InventoryTransferId);
        yield return (nameof(ReliefRequestId), ReliefRequestId);
        yield return (nameof(SourceReliefHubId), SourceReliefHubId);
        yield return (nameof(DestinationReliefHubId), DestinationReliefHubId);
        yield return (nameof(DestinationShelterId), DestinationShelterId);
        yield return (nameof(IntendedAssigneeUserId), IntendedAssigneeUserId);
    }
}

public class CreateDeliveryItemRequest
{
    [NonEmptyGuid]
    public Guid? DonationItemId { get; set; }
    [NonEmptyGuid]
    public Guid? InventoryItemId { get; set; }
    [NonEmptyGuid]
    public Guid? InventoryAllocationId { get; set; }

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal PlannedQuantity { get; set; }

    internal IEnumerable<Guid> SourceReferences()
    {
        if (DonationItemId.HasValue) yield return DonationItemId.Value;
        if (InventoryItemId.HasValue) yield return InventoryItemId.Value;
        if (InventoryAllocationId.HasValue) yield return InventoryAllocationId.Value;
    }
}

public class DeliveryAcceptanceRequest : IValidatableObject
{
    [Required]
    public bool? Accept { get; set; }

    [StringLength(1000)]
    public string? RejectionReason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Accept == false && string.IsNullOrWhiteSpace(RejectionReason))
            yield return new ValidationResult("A nonblank rejection reason is required.", [nameof(RejectionReason)]);
        if (Accept == true && !string.IsNullOrWhiteSpace(RejectionReason))
            yield return new ValidationResult("A rejection reason is only valid when rejecting.", [nameof(RejectionReason)]);
    }
}

public class DeliveryPickupRequest : IValidatableObject
{
    [Required, MinLength(1)]
    public List<DeliveryPickupItemRequest>? Items { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Items is null || Items.Count == 0)
            yield return new ValidationResult("At least one pickup item is required.", [nameof(Items)]);
        if (Items?.Any(item => item is null) == true)
            yield return new ValidationResult("Pickup items cannot contain null entries.", [nameof(Items)]);
        var ids = (Items ?? []).Where(item => item is not null).Select(item => item.DeliveryItemId).ToList();
        if (ids.Distinct().Count() != ids.Count)
            yield return new ValidationResult("Duplicate delivery item IDs are not allowed.", [nameof(Items)]);
    }
}

public class DeliveryPickupItemRequest
{
    [Required, NonEmptyGuid]
    public Guid? DeliveryItemId { get; set; }

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal PickedUpQuantity { get; set; }
}

public class UpdateDeliveryStatusRequest : IValidatableObject
{
    [Required, EnumDataType(typeof(DeliveryStatus))]
    public DeliveryStatus? Status { get; set; }

    [StringLength(1000)]
    public string? Reason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Status is not DeliveryStatus.InTransit and not DeliveryStatus.AwaitingConfirmation)
            yield return new ValidationResult("Only InTransit or AwaitingConfirmation may be requested.", [nameof(Status)]);
    }
}

public class ConfirmDeliveryRequest : IValidatableObject
{
    [Required, StringLength(128), ReliefNotWhitespace]
    public string ConfirmationOperationReference { get; set; } = string.Empty;

    [Required, MinLength(1)]
    public List<DeliveryConfirmationItemRequest>? Items { get; set; } = [];

    [StringLength(1000)]
    public string? DiscrepancyNotes { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Items is null || Items.Count == 0)
            yield return new ValidationResult("At least one confirmation item is required.", [nameof(Items)]);
        if (Items?.Any(item => item is null) == true)
            yield return new ValidationResult("Confirmation items cannot contain null entries.", [nameof(Items)]);
        var ids = (Items ?? []).Where(item => item is not null).Select(item => item.DeliveryItemId).ToList();
        if (ids.Distinct().Count() != ids.Count)
            yield return new ValidationResult("Duplicate delivery item IDs are not allowed.", [nameof(Items)]);
    }
}

public class DeliveryConfirmationItemRequest
{
    [Required, NonEmptyGuid]
    public Guid? DeliveryItemId { get; set; }

    [Required, Range(typeof(decimal), "0", "1000000")]
    public decimal? ConfirmedReceivedQuantity { get; set; }
}

public class DeliveryResponse
{
    public Guid Id { get; set; }
    public DeliveryRouteType RouteType { get; set; }
    public Guid? DonationId { get; set; }
    public Guid? InventoryTransferId { get; set; }
    public Guid? ReliefRequestId { get; set; }
    public Guid? SourceReliefHubId { get; set; }
    public Guid? DestinationReliefHubId { get; set; }
    public Guid? DestinationShelterId { get; set; }
    public DeliveryStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? PickedUpAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public IReadOnlyList<DeliveryItemResponse> Items { get; set; } = [];
    public IReadOnlyList<DeliveryAssignmentResponse> Assignments { get; set; } = [];
    public IReadOnlyList<DeliveryStatusHistoryResponse> StatusHistory { get; set; } = [];
    public IReadOnlyList<DeliveryConfirmationResponse> Confirmations { get; set; } = [];
}

public class DeliveryItemResponse
{
    public Guid Id { get; set; }
    public Guid? DonationItemId { get; set; }
    public Guid? InventoryItemId { get; set; }
    public Guid? InventoryAllocationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DonationCategory Category { get; set; }
    public string UnitOfMeasurement { get; set; } = string.Empty;
    public decimal PlannedQuantity { get; set; }
    public decimal PickedUpQuantity { get; set; }
    public decimal ConfirmedReceivedQuantity { get; set; }
}

public class DeliveryAssignmentResponse
{
    public Guid Id { get; set; }
    public DeliveryActorType ActorType { get; set; }
    public DeliveryAssignmentStatus Status { get; set; }
    public DateTime AssignedAtUtc { get; set; }
    public DateTime? RespondedAtUtc { get; set; }
}

public class DeliveryStatusHistoryResponse
{
    public DeliveryStatus? PreviousStatus { get; set; }
    public DeliveryStatus NewStatus { get; set; }
    public DateTime TimestampUtc { get; set; }
}

public class DeliveryConfirmationResponse
{
    public Guid Id { get; set; }
    public Guid DeliveryItemId { get; set; }
    public decimal ConfirmedReceivedQuantity { get; set; }
    public decimal MissingQuantity { get; set; }
    public DateTime ConfirmedAtUtc { get; set; }
}

public sealed class VerifyPickupCredentialRequest : IValidatableObject
{
    [Required, StringLength(16)]
    public string CredentialType { get; set; } = string.Empty;

    [Required, StringLength(256)]
    public string Credential { get; set; } = string.Empty;

    [Required, StringLength(128)]
    public string ConfirmationOperationReference { get; set; } = string.Empty;

    [Required, MinLength(1)]
    public List<DeliveryPickupItemRequest>? Items { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!CredentialType.Equals("qr", StringComparison.OrdinalIgnoreCase)
            && !CredentialType.Equals("otp", StringComparison.OrdinalIgnoreCase))
            yield return new ValidationResult("CredentialType must be qr or otp.", [nameof(CredentialType)]);
        if (CredentialType.Equals("otp", StringComparison.OrdinalIgnoreCase)
            && (Credential.Length != 6 || !Credential.All(char.IsAsciiDigit)))
            yield return new ValidationResult("OTP must contain exactly six digits.", [nameof(Credential)]);
    }
}

public sealed class PickupCredentialResponse
{
    public Guid DeliveryId { get; set; }
    public string QrPayload { get; set; } = string.Empty;
    public string Otp { get; set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; set; }
}
