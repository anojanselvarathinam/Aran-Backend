namespace Aran.Api.Modules.RescueLink.Relief;

public class InventoryReceipt
{
    public Guid Id { get; set; }

    public Guid ReliefHubId { get; set; }

    public Guid InventoryItemId { get; set; }

    public Guid DonationId { get; set; }

    public Guid DonationItemId { get; set; }

    public decimal ReceivedQuantity { get; set; }

    public Guid ReceivingActorUserId { get; set; }

    public string ReceiptOperationReference { get; set; } = string.Empty;

    /// <summary>OperationReference-V1 canonical bytes, derived by OperationReferenceNormalizer.</summary>
    public byte[] ReceiptOperationReferenceKey { get; set; } = [];

    public string? Notes { get; set; }

    public DateTime ReceivedAtUtc { get; set; }
}
