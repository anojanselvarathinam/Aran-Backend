namespace Aran.Api.Modules.RescueLink.Relief;

public class DeliveryStatusHistory
{
    public Guid Id { get; set; }

    public Guid DeliveryId { get; set; }

    public DeliveryStatus? PreviousStatus { get; set; }

    public DeliveryStatus NewStatus { get; set; }

    public Guid ActorUserId { get; set; }

    public string? Reason { get; set; }

    public DateTime TimestampUtc { get; set; }
}
