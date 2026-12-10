namespace Aran.Api.Modules.RescueLink.Donations;

public class Donation
{
    public Guid Id { get; set; }

    public Guid DonorUserId { get; set; }

    public string DonorName { get; set; } = string.Empty;

    public string DonorPhone { get; set; } = string.Empty;

    public string? DonorEmail { get; set; }

    public string CollectionAddress { get; set; } = string.Empty;

    public decimal? CollectionLatitude { get; set; }

    public decimal? CollectionLongitude { get; set; }

    public DonationDeliveryMethod DeliveryMethod { get; set; }
    public Guid? ReliefRequestId { get; set; }

    public DonationStatus Status { get; set; } = DonationStatus.Pending;

    public string? ReviewReason { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<DonationItem> Items { get; set; } = new List<DonationItem>();

    public ICollection<DonationStatusHistory> StatusHistory { get; set; } = new List<DonationStatusHistory>();
}
