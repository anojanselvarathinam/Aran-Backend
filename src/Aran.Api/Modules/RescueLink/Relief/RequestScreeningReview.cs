namespace Aran.Api.Modules.RescueLink.Relief;

public class RequestScreeningReview
{
    public Guid Id { get; set; }

    public Guid ScreeningResultId { get; set; }

    public Guid ReviewerUserId { get; set; }

    public ScreeningReviewDecision Decision { get; set; }

    public string ReviewReason { get; set; } = string.Empty;

    public DateTime ReviewedAtUtc { get; set; }
}
