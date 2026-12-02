namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class ArrivalStatuses
{
    public const string Pending = "Pending";
    public const string Confirmed = "Confirmed";
    public const string Disputed = "Disputed";
}

public sealed class ArrivalReport
{
    public Guid ReportId { get; set; }
    public Guid JobId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime ReportedAtUtc { get; set; }
    public string Status { get; set; } = ArrivalStatuses.Pending;
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DisputeReason { get; set; }
    public Job Job { get; set; } = null!;
}

public static class CompletionReviewSources
{
    public const string CustomerRejection = "CustomerRejection";
    public const string NoConfirmation = "NoConfirmation";
}

public static class CompletionReviewStatuses
{
    public const string Open = "Open";
    public const string Reviewed = "Reviewed";
}

public sealed class CompletionReview
{
    public Guid ReviewId { get; set; }
    public Guid JobId { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Status { get; set; } = CompletionReviewStatuses.Open;
    public string? CustomerReason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? AdminNote { get; set; }
    public Job Job { get; set; } = null!;
}

public static class JobIssueCategories
{
    public const string ProviderLeft = "ProviderLeft";
    public const string WorkIncomplete = "WorkIncomplete";
    public const string ProviderNotResponding = "ProviderNotResponding";
    public const string Other = "Other";
}

public sealed class JobIssue
{
    public Guid IssueId { get; set; }
    public Guid JobId { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Guid ReportedByUserId { get; set; }
    public DateTime ReportedAtUtc { get; set; }
    public Job Job { get; set; } = null!;
}

public static class JobResolutionOutcomes
{
    public const string ResumeWork = "ResumeWork";
    public const string VerifiedCompletion = "VerifiedCompletion";
    public const string TerminateIncomplete = "TerminateIncomplete";
    public const string ContinueInvestigation = "ContinueInvestigation";
}

public sealed class JobResolution
{
    public Guid ResolutionId { get; set; }
    public Guid JobId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? EvidenceSummary { get; set; }
    public Guid AdminUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Job Job { get; set; } = null!;
}
