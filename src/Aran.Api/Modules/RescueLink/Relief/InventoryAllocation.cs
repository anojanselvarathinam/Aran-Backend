namespace Aran.Api.Modules.RescueLink.Relief;

public class InventoryAllocation
{
    public Guid Id { get; set; }

    public Guid InventoryItemId { get; set; }

    public Guid ReliefRequestId { get; set; }

    public decimal AllocatedQuantity { get; set; }

    public InventoryAllocationStatus Status { get; set; } = InventoryAllocationStatus.Pending;

    public Guid AllocatingActorUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
