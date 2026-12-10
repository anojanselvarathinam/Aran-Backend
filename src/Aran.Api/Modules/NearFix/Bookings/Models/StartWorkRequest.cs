namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class StartWorkRequestStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";
}

public sealed class StartWorkRequest
{
    public Guid RequestId { get; set; }
    public Guid JobId { get; set; }
    public string Status { get; set; } = StartWorkRequestStatuses.Pending;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? ReminderAtUtc { get; set; }
    public DateTime? ReminderSentAtUtc { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public string? Reason { get; set; }
    public Job Job { get; set; } = null!;
}

public sealed class StartWorkRequestHistory
{
    public Guid HistoryId { get; set; }
    public Guid RequestId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string? Reason { get; set; }
    public StartWorkRequest Request { get; set; } = null!;
}
