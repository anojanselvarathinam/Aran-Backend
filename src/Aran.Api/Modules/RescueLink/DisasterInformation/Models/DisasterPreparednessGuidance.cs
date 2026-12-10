namespace Aran.Api.Modules.RescueLink.DisasterInformation.Models;

public class DisasterPreparednessGuidance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DisasterInformationId { get; set; }
    public DisasterInformation? DisasterInformation { get; set; }

    public required string TitleEnglish { get; set; }
    public required string TitleSinhala { get; set; }
    public required string TitleTamil { get; set; }
    public required string ContentEnglish { get; set; }
    public required string ContentSinhala { get; set; }
    public required string ContentTamil { get; set; }
    public required string Category { get; set; }
    public required string SourceAttribution { get; set; }

    public VerificationStatus VerificationStatus { get; set; } = VerificationStatus.Pending;
    public PublicationStatus PublicationStatus { get; set; } = PublicationStatus.Draft;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}
