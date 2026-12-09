namespace Aran.Api.Modules.RescueLink.Relief;

public sealed class PickupCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeliveryId { get; set; }
    public Guid DonationId { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid IssuedToUserId { get; set; }
    public byte[] QrHash { get; set; } = [];
    public byte[] OtpHash { get; set; } = [];
    public string Purpose { get; set; } = "pickup";
    public DateTime IssuedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime ReissueAvailableAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
}
