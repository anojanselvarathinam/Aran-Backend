using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Relief;

public class AnalyzeScreeningRequest
{
    [Required, EnumDataType(typeof(ScreeningRequestType))]
    public ScreeningRequestType? RequestType { get; set; }
}

public class ReviewScreeningRequest
{
    [Required, EnumDataType(typeof(ScreeningReviewDecision))]
    public ScreeningReviewDecision? Decision { get; set; }

    [Required, StringLength(1000), ReliefNotWhitespace]
    public string ReviewReason { get; set; } = string.Empty;
}

/// <summary>Advisory screening response; no flags does not establish that a request is genuine.</summary>
public class ScreeningResultResponse
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public ScreeningRequestType RequestType { get; set; }
    public ScreeningOutcome Outcome { get; set; }
    public ScreeningReviewStatus ReviewStatus { get; set; }
    public string RuleSetVersion { get; set; } = string.Empty;
    public DateTime AnalyzedAtUtc { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public IReadOnlyList<ScreeningFlagResponse> Flags { get; set; } = [];
    public IReadOnlyList<ScreeningReviewResponse> Reviews { get; set; } = [];
}

public class ScreeningFlagResponse
{
    public Guid Id { get; set; }
    public ScreeningFlagType Type { get; set; }
    public ScreeningFlagSeverity Severity { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public DateTime DetectedAtUtc { get; set; }
}

public class ScreeningReviewResponse
{
    public Guid Id { get; set; }
    public ScreeningReviewDecision Decision { get; set; }
    public DateTime ReviewedAtUtc { get; set; }
}
