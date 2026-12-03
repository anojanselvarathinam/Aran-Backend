using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Relief;

public record ReliefItemDto(
    [Required, StringLength(100)] string Category,
    [Required, StringLength(200)] string ItemName,
    [Required, StringLength(30)] string Unit,
    [Range(1, 1000000)] decimal Quantity);

public class ReliefRequestCreateDto : IValidatableObject
{
    [Range(1, 100000)] public int AffectedPersonCount { get; init; }
    [EnumDataType(typeof(ReliefUrgency))]
    public ReliefUrgency Urgency { get; init; }
    [Required, StringLength(1000)] public required string LocationDescription { get; init; }
    [Range(-90, 90)] public double? Latitude { get; init; }
    [Range(-180, 180)] public double? Longitude { get; init; }
    [Required, MinLength(1), MaxLength(50)] public required List<ReliefItemDto> Items { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if ((Latitude.HasValue && !Longitude.HasValue) || (!Latitude.HasValue && Longitude.HasValue))
            yield return new ValidationResult(
                "Latitude and longitude must both be provided as a coordinate pair.",
                [nameof(Latitude), nameof(Longitude)]);
    }
}
public class ReliefRequestCorrectionDto : ReliefRequestCreateDto { }
public class ReliefReviewDto { [Required, StringLength(2000)] public required string AdminNotes { get; init; } }
public class ReliefStatusDto { [EnumDataType(typeof(ReliefRequestStatus))] public ReliefRequestStatus Status { get; init; } [StringLength(1000)] public string? Note { get; init; } }
