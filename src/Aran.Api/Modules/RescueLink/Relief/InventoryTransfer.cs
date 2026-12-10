namespace Aran.Api.Modules.RescueLink.Relief;

public class InventoryTransfer
{
    public Guid Id { get; set; }

    public Guid SourceReliefHubId { get; set; }

    public Guid DestinationReliefHubId { get; set; }

    public Guid SourceInventoryItemId { get; set; }

    public Guid? DestinationInventoryItemId { get; set; }

    public decimal TransferQuantity { get; set; }

    public InventoryTransferStatus Status { get; set; } = InventoryTransferStatus.Pending;

    public Guid InitiatingActorUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? ReceivedAtUtc { get; set; }
}
