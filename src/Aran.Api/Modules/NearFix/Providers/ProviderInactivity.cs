namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderInactivityReminder
{
    public Guid ReminderId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid CycleId { get; set; }
    public DateTime OfflineSinceUtc { get; set; }
    public string Status { get; set; } = "Pending";
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class ProviderReminderAttempt
{
    public Guid AttemptId { get; set; }
    public Guid ReminderId { get; set; }
    public int Number { get; set; }
    public string Status { get; set; } = "Started";
    public DateTime StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

public sealed class ProviderReactivationRequest
{
    public Guid RequestId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid CycleId { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTime RequestedAtUtc { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewNotes { get; set; }
}
