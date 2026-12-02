using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;

namespace Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;

public class DisasterInformationCreateDto : IValidatableObject
{
    [Required, StringLength(200)] public required string TitleEnglish { get; init; }
    [Required, StringLength(200)] public required string TitleSinhala { get; init; }
    [Required, StringLength(200)] public required string TitleTamil { get; init; }
    [Required, StringLength(10000)] public required string ContentEnglish { get; init; }
    [Required, StringLength(10000)] public required string ContentSinhala { get; init; }
    [Required, StringLength(10000)] public required string ContentTamil { get; init; }
    [Required, StringLength(100)] public required string Category { get; init; }
    [Required, StringLength(500)] public required string SourceAttribution { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow)
            yield return new ValidationResult("ExpiresAt must be in the future when provided.", [nameof(ExpiresAt)]);
    }
}

public class DisasterInformationUpdateDto : DisasterInformationCreateDto { }

public class DisasterInformationStatusDto
{
    [Required, EnumDataType(typeof(VerificationStatus))]
    public required VerificationStatus VerificationStatus { get; init; }

    [Required, EnumDataType(typeof(PublicationStatus))]
    public required PublicationStatus PublicationStatus { get; init; }
}

public class DisasterPreparednessGuidanceCreateDto
{
    [Required] public required Guid DisasterInformationId { get; init; }
    [Required, StringLength(200)] public required string TitleEnglish { get; init; }
    [Required, StringLength(200)] public required string TitleSinhala { get; init; }
    [Required, StringLength(200)] public required string TitleTamil { get; init; }
    [Required, StringLength(10000)] public required string ContentEnglish { get; init; }
    [Required, StringLength(10000)] public required string ContentSinhala { get; init; }
    [Required, StringLength(10000)] public required string ContentTamil { get; init; }
    [Required, StringLength(100)] public required string Category { get; init; }
    [Required, StringLength(500)] public required string SourceAttribution { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
}

public class DisasterPreparednessGuidanceStatusDto
{
    [Required, EnumDataType(typeof(VerificationStatus))]
    public required VerificationStatus VerificationStatus { get; init; }

    [Required, EnumDataType(typeof(PublicationStatus))]
    public required PublicationStatus PublicationStatus { get; init; }
}
