namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class JobStatuses
{
    public const string Pending = "Pending";
    public const string InProgress = "InProgress";
    public const string AwaitingConfirmation = "AwaitingConfirmation";
    public const string Disputed = "Disputed";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string Terminated = "Terminated";
}

public sealed class Job
{
    public Guid JobId { get; set; }
    public Guid BookingId { get; set; }
    public Guid ProviderId { get; set; }
    public string Status { get; set; } = JobStatuses.Pending;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? WorkCompletedAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public DateTime? TerminatedAtUtc { get; set; }
    public Guid? TerminatedByUserId { get; set; }
    public DateTime? AdminVerifiedAtUtc { get; set; }
    public Guid? AdminVerifiedByUserId { get; set; }
    public Booking Booking { get; set; } = null!;
}

public sealed class JobStatusHistory
{
    public Guid HistoryId { get; set; }
    public Guid JobId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Job Job { get; set; } = null!;
    public Infrastructure.Persistence.Entities.User? Actor { get; set; }
}
