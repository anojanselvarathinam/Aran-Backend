using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Relief;

public enum ReliefUrgency { Low, Normal, High, Critical }
public enum ReliefRequestStatus { Submitted, UnderReview, Approved, PartiallyFulfilled, Fulfilled, Rejected, Cancelled }

public class ReliefRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(200)] public string? OwnerId { get; set; }
    public Guid? OwnerGuestId { get; set; }
    [Range(1, 100000)] public int AffectedPersonCount { get; set; }
    public ReliefUrgency Urgency { get; set; }
    [Required, MaxLength(1000)] public required string LocationDescription { get; set; }
    [Range(-90, 90)] public double? Latitude { get; set; }
    [Range(-180, 180)] public double? Longitude { get; set; }
    public ReliefRequestStatus Status { get; set; } = ReliefRequestStatus.Submitted;
    [MaxLength(2000)] public string? AdminNotes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<ReliefRequestItem> Items { get; set; } = [];
    public ICollection<ReliefRequestStatusHistory> StatusHistory { get; set; } = [];
}

public class ReliefRequestItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReliefRequestId { get; set; }
    public ReliefRequest? ReliefRequest { get; set; }
    [Required, MaxLength(100)] public required string Category { get; set; }
    [Required, MaxLength(200)] public required string ItemName { get; set; }
    [Required, MaxLength(30)] public required string Unit { get; set; }
    [Range(1, 1000000)] public decimal Quantity { get; set; }
}

public class ReliefRequestStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReliefRequestId { get; set; }
    public ReliefRequest? ReliefRequest { get; set; }
    public ReliefRequestStatus? PreviousStatus { get; set; }
    public ReliefRequestStatus NewStatus { get; set; }
    [Required, MaxLength(200)] public required string ChangedBy { get; set; }
    [MaxLength(1000)] public string? Note { get; set; }
    public DateTimeOffset ChangedAt { get; set; } = DateTimeOffset.UtcNow;
}
