namespace Aran.Api.Modules.RescueLink.Donations;

public class DonationItem
{
    public Guid Id { get; set; }

    public Guid DonationId { get; set; }

    public DonationCategory Category { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Quantity { get; set; }

    public string UnitOfMeasurement { get; set; } = string.Empty;

    public string? Description { get; set; }
}
