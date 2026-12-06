namespace Aran.Api.Modules.RescueLink.Relief;

public class InventoryTransaction
{
    public Guid Id { get; set; }

    public Guid InventoryItemId { get; set; }

    public InventoryTransactionType Type { get; set; }

    public decimal Quantity { get; set; }

    public decimal AvailableQuantityBefore { get; set; }

    public decimal ReservedQuantityBefore { get; set; }

    public decimal DistributedQuantityBefore { get; set; }

    public decimal AvailableQuantityAfter { get; set; }

    public decimal ReservedQuantityAfter { get; set; }

    public decimal DistributedQuantityAfter { get; set; }

    public string RelatedOperationReference { get; set; } = string.Empty;

    public Guid ActorUserId { get; set; }

    public DateTime TimestampUtc { get; set; }
}
