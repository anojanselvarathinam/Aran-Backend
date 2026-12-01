namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class RatingDirections
{
    public const string CustomerToProvider = "CustomerToProvider";
    public const string ProviderToCustomer = "ProviderToCustomer";
}

public static class RatingModerationStatuses
{
    public const string Clear = "Clear";
    public const string Reported = "Reported";
    public const string Hidden = "Hidden";
}

public sealed class JobRating
{
    public Guid RatingId { get; set; }
    public Guid JobId { get; set; }
    public Guid ReviewerUserId { get; set; }
    public Guid ReviewedUserId { get; set; }
    public Guid ProviderId { get; set; }
    public string Direction { get; set; } = string.Empty;
    public int Stars { get; set; }
    public string? ReviewText { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public string ModerationStatus { get; set; } = RatingModerationStatuses.Clear;
    public DateTime? ReportedAtUtc { get; set; }
    public Guid? ReportedByUserId { get; set; }
    public string? ReportReason { get; set; }
    public Job Job { get; set; } = null!;
}

public sealed class JobRatingModeration
{
    public Guid ModerationId { get; set; }
    public Guid RatingId { get; set; }
    public Guid ActorUserId { get; set; }
    public string PreviousStatus { get; set; } = string.Empty;
    public string NewStatus { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public JobRating Rating { get; set; } = null!;
}
