namespace Aran.Api.Modules.NearFix.Bookings.DTOs;

public sealed record JobResponse(Guid JobId, Guid BookingId, Guid ProviderId, Guid CustomerUserId,
    string Status, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? StartedAtUtc,
    DateTime? WorkCompletedAtUtc, DateTime? ConfirmedAtUtc, DateTime? CancelledAtUtc,
    Guid? ActiveStartRequestId = null, DateTime? TerminatedAtUtc = null,
    DateTime? AdminVerifiedAtUtc = null, Guid? AdminVerifiedByUserId = null);

public sealed class StartWorkDecisionRequest
{
    public Guid RequestId { get; init; }
    public string? Reason { get; init; }
}

public sealed record StartWorkRequestResponse(Guid RequestId, Guid JobId, string Status,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc, DateTime? ReminderAtUtc,
    DateTime? ExpiresAtUtc, string? Reason);

public sealed record JobPage(JobResponse[] Items, int Page, int PageSize);

public sealed record JobHistoryResponse(Guid HistoryId, Guid JobId, string? PreviousStatus,
    string NewStatus, Guid? ActorUserId, DateTime CreatedAtUtc);
