using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

public class DeliveryItem
{
    public Guid Id { get; set; }

    public Guid DeliveryId { get; set; }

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
