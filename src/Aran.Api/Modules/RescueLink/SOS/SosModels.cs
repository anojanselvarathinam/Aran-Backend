namespace Aran.Api.Modules.RescueLink.Sos;

public enum SosReviewStatus { AwaitingReview, UnderReview, Reviewed }
public enum SosReporterType { RegisteredUser, Guest }

public sealed class SosRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClientRequestId { get; set; }
    public Guid? OwnerUserId { get; set; }
    public Guid? OwnerGuestId { get; set; }
    public required string CanonicalHash { get; set; }
    public required string ReporterType { get; set; }
    public bool IsForSelf { get; set; }
    public string? AffectedPersonName { get; set; }
    public string? EmergencyCategory { get; set; }
    public string? Description { get; set; }
    public string? ReporterPhone { get; set; }
    public string? AffectedPersonPhone { get; set; }
    public string? LocationDescription { get; set; }
    public string? NearbyLandmark { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? LocationAccuracyMeters { get; set; }
    public DateTimeOffset? LocationCapturedAtUtc { get; set; }
    public int? AffectedPeopleCount { get; set; }
    public string? Urgency { get; set; }
    public SosReviewStatus ReviewStatus { get; set; } = SosReviewStatus.AwaitingReview;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ServerReceivedAtUtc { get; set; }
    public string ServerReceiptStatus { get; set; } = "Received";
    public string PersonalSmsStatus { get; set; } = "NotPrepared";
    public string DemonstrationReceiverStatus { get; set; } = "NotConfigured";
    public string DemonstrationSmsStatus { get; set; } = "NotConfigured";
    public Guid? CorrectedByAdminId { get; set; }
    public DateTimeOffset? LocationCorrectedAtUtc { get; set; }
    public double? CorrectedLatitude { get; set; }
    public double? CorrectedLongitude { get; set; }
    public string? LocationCorrectionReason { get; set; }
    public ICollection<SosRequestHistory> History { get; set; } = new List<SosRequestHistory>();
    public ICollection<SosAlertRecipient> Recipients { get; set; } = new List<SosAlertRecipient>();
}

public sealed class SosRequestHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SosRequestId { get; set; }
    public required string EventType { get; set; }
    public string? PreviousValue { get; set; }
    public string? NewValue { get; set; }
    public required string ChangedBy { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset ChangedAtUtc { get; set; }
    public SosRequest? SosRequest { get; set; }
}

public sealed class SosAlertRecipient
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SosRequestId { get; set; }
    public Guid? EmergencyContactId { get; set; }
    public required string DisplayName { get; set; }
    public required string PhoneNumber { get; set; }
    public required string DestinationType { get; set; }
    public SosRequest? SosRequest { get; set; }
}

public sealed class EmergencyContact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public required string Name { get; set; }
    public required string PhoneNumber { get; set; }
    public required string NormalizedPhoneNumber { get; set; }
    public string? Relationship { get; set; }
    public bool NotifyOnSos { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
