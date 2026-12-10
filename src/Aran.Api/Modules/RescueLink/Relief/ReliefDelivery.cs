namespace Aran.Api.Modules.RescueLink.Relief;

public class ReliefDelivery
{
    public Guid Id { get; set; }

    public DeliveryRouteType RouteType { get; set; }

    public Guid? DonationId { get; set; }

    public Guid? InventoryTransferId { get; set; }

    public Guid? ReliefRequestId { get; set; }

    public Guid? SourceReliefHubId { get; set; }

    public Guid? DestinationReliefHubId { get; set; }

    public Guid? DestinationShelterId { get; set; }

    public DeliveryStatus Status { get; set; } = DeliveryStatus.PendingAssignment;

    public Guid CreatedByActorUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? PickedUpAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? PickupArrivedAtUtc { get; set; }
    public DateTime? DestinationArrivedAtUtc { get; set; }

    public ICollection<DeliveryItem> Items { get; set; } = new List<DeliveryItem>();

    public ICollection<DeliveryAssignment> Assignments { get; set; } = new List<DeliveryAssignment>();

    public ICollection<DeliveryStatusHistory> StatusHistory { get; set; } = new List<DeliveryStatusHistory>();

    public ICollection<DeliveryConfirmation> Confirmations { get; set; } = new List<DeliveryConfirmation>();
}
