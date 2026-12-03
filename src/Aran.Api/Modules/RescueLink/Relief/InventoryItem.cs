using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

public class InventoryItem
{
    public Guid Id { get; set; }

    public Guid ReliefHubId { get; set; }

    public string Name { get; set; } = string.Empty;

    public DonationCategory Category { get; set; }

    public string UnitOfMeasurement { get; set; } = string.Empty;

    public decimal AvailableQuantity { get; set; }

    public decimal ReservedQuantity { get; set; }

    public decimal DistributedQuantity { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
