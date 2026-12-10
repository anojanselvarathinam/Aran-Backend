namespace Aran.Api.Modules.NearFix.Bookings.DTOs;

public sealed record ReportArrivalRequest(double? Latitude, double? Longitude);
public sealed record ArrivalDecisionRequest(Guid ReportId, string? Reason);
// Raw coordinates remain in the protected evidence table, not in routine API responses.
public sealed record ArrivalResponse(Guid ReportId, Guid JobId, string Status,
    DateTime ReportedAtUtc, DateTime? DecidedAtUtc, string? DisputeReason);

public sealed record CompletionRejectionRequest(string? Reason);
public sealed record CompletionReviewNoteRequest(string? Note);
public sealed record CompletionReviewResponse(Guid ReviewId, Guid JobId, string JobStatus,
    string Source, string Status, string? CustomerReason, DateTime CreatedAtUtc,
    Guid? ReviewedByUserId, DateTime? ReviewedAtUtc, string? AdminNote);
public sealed record CompletionReviewQueueItem(Guid JobId, Guid BookingId, string JobStatus,
    DateTime? WorkCompletedAtUtc, Guid? ReviewId, string? ReviewStatus);
public sealed record JobIssueRequest(string? Category, string? Description);
public sealed record JobIssueResponse(Guid IssueId, Guid JobId, string Category,
    string Description, Guid ReportedByUserId, DateTime ReportedAtUtc, string JobStatus);
public sealed record JobResolutionRequest(string? Outcome, string? Reason, string? EvidenceSummary);
public sealed record JobResolutionResponse(Guid ResolutionId, Guid JobId, string Outcome,
    string Reason, string? EvidenceSummary, Guid AdminUserId, DateTime CreatedAtUtc,
    string JobStatus, string BookingStatus);
public sealed record AdminArrivalEvidence(Guid ReportId, double Latitude, double Longitude,
    DateTime ReportedAtUtc, string Status, DateTime? DecidedAtUtc, string? DisputeReason);
public sealed record AdminJobCaseResponse(Guid JobId, Guid BookingId, Guid CustomerUserId,
    Guid ProviderUserId, string JobStatus, string BookingStatus,
    DateTime? WorkCompletedAtUtc, DateTime? CompletionResponseDueAtUtc,
    AdminArrivalEvidence? Arrival, CompletionReviewResponse[] Reviews,
    JobIssueResponse[] Issues, JobResolutionResponse[] Resolutions);
