namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>A possible inconsistency for human consideration, never proof of fraud.</summary>
public class RequestScreeningFlag
{
    public Guid Id { get; set; }

    public Guid ScreeningResultId { get; set; }

    public ScreeningFlagType Type { get; set; }

    public ScreeningFlagSeverity Severity { get; set; }

    public string Explanation { get; set; } = string.Empty;

    public Guid? RelatedRequestId { get; set; }

    public DateTime DetectedAtUtc { get; set; }
}
