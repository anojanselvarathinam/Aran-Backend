namespace Aran.Api.Modules.RescueLink.Donations;

public class DonationStatusHistory
{
    public Guid Id { get; set; }

    public Guid DonationId { get; set; }

    public DonationStatus? PreviousStatus { get; set; }

    public DonationStatus NewStatus { get; set; }

    public Guid ActorUserId { get; set; }

    public string? Reason { get; set; }

    public DateTime TimestampUtc { get; set; }
}
