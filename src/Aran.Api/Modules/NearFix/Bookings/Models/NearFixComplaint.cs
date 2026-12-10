namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class ComplaintCategories
{
    public const string PaymentIssue = "PaymentIssue";
    public const string CommissionIssue = "CommissionIssue";
    public const string UserBehaviour = "UserBehaviour";
    public const string FraudReport = "FraudReport";
    public const string TechnicalIssue = "TechnicalIssue";
    public const string AccountIssue = "AccountIssue";
    public const string WorkStartExpiry = "WorkStartExpiry";
    public const string Other = "Other";
    public static bool Valid(string? value) => value is PaymentIssue or CommissionIssue
        or UserBehaviour or FraudReport or TechnicalIssue or AccountIssue or WorkStartExpiry or Other;
}

public static class ComplaintStatuses
{
    public const string Pending = "Pending";
    public const string UnderReview = "UnderReview";
    public const string Resolved = "Resolved";
    public const string Rejected = "Rejected";
}

public static class ComplaintRoles
{
    public const string Customer = "Customer";
    public const string Provider = "Provider";
}

public sealed class NearFixComplaint
{
    public Guid ComplaintId { get; set; }
    public Guid ComplainantUserId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string ComplainantRole { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Guid? JobId { get; set; }
    public Guid? RelatedJobIssueId { get; set; }
    public Guid? RelatedRatingId { get; set; }
    public string Status { get; set; } = ComplaintStatuses.Pending;
    public string? FinalResponse { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class NearFixComplaintHistory
{
    public Guid HistoryId { get; set; }
    public Guid ComplaintId { get; set; }
    public Guid ActorUserId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = string.Empty;
    public string? AdminReason { get; set; }
    public string? UserResponse { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
