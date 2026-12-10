namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Advisory, rule-based screening only; absence of flags does not verify a request as genuine.</summary>
public class RequestScreeningResult
{
    public Guid Id { get; set; }

    public Guid RequestId { get; set; }

    public ScreeningRequestType RequestType { get; set; }

    public ScreeningOutcome Outcome { get; set; }

    public ScreeningReviewStatus ReviewStatus { get; set; }

    public string RuleSetVersion { get; set; } = string.Empty;

    public Guid AnalyzedByActorUserId { get; set; }

    public DateTime AnalyzedAtUtc { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }

    public ICollection<RequestScreeningFlag> Flags { get; set; } = new List<RequestScreeningFlag>();

    public ICollection<RequestScreeningReview> Reviews { get; set; } = new List<RequestScreeningReview>();
}
