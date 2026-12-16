using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.NearFix.Bookings.Services;

namespace Aran.Api.Modules.NearFix.Providers;

public abstract class ProviderSaveRequest : IValidatableObject
{
    [Required]
    [StringLength(150, MinimumLength = 1)]
    public string DisplayName { get; init; } = string.Empty;

    public string? Description { get; init; }

    [Range(0, int.MaxValue)]
    public int ExperienceYears { get; init; }

    [Range(-90, 90)]
    public double? Latitude { get; init; }

    [Range(-180, 180)]
    public double? Longitude { get; init; }

    [Required]
    [MinLength(1)]
    public List<Guid> CategoryIds { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            yield return new ValidationResult("Display name is required.", [nameof(DisplayName)]);
        }

        if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Trim().Length > 150)
        {
            yield return new ValidationResult("Display name must contain 1 to 150 characters.", [nameof(DisplayName)]);
        }

        if (Latitude.HasValue != Longitude.HasValue)
        {
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(Latitude), nameof(Longitude)]);
        }

        if (CategoryIds.Count == 0)
        {
            yield return new ValidationResult("At least one category is required.", [nameof(CategoryIds)]);
        }
        else if (CategoryIds.Any(categoryId => categoryId == Guid.Empty))
        {
            yield return new ValidationResult("Category IDs must be non-empty UUIDs.", [nameof(CategoryIds)]);
        }
        else if (CategoryIds.Distinct().Count() != CategoryIds.Count)
        {
            yield return new ValidationResult("Duplicate category assignments are not allowed.", [nameof(CategoryIds)]);
        }
    }
}

public sealed class ProviderCreateRequest : ProviderSaveRequest { }

public sealed class ProviderUpdateRequest : ProviderSaveRequest { }

public sealed class ProviderStatusUpdateRequest : IValidatableObject
{
    [Required]
    public bool? IsAvailable { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsAvailable.HasValue)
        {
            yield return new ValidationResult("Availability must be specified.", [nameof(IsAvailable)]);
        }
    }
}

public sealed record ProviderCategoryResponse(Guid CategoryId, string Name);

public sealed record ProviderResponse(
    Guid ProviderId,
    string DisplayName,
    string? Description,
    int ExperienceYears,
    ProviderVerificationStatus VerificationStatus,
    bool IsAvailable,
    IReadOnlyList<ProviderCategoryResponse> Categories,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public string Availability { get; init; } = "Unknown";
    public RatingSummary? Rating { get; init; }
    /// <summary>
    /// The district the provider serves from (their registered service centre), or null when none is
    /// registered. Only the district name is public: the provider's coordinates are never returned.
    /// </summary>
    public string? ServiceArea { get; init; }
}

/// <summary>How a signed-in customer can phone a provider.</summary>
public sealed record ProviderContactResponse(Guid ProviderId, string DisplayName, string Phone);

public sealed record NearbyProviderResponse(
    Guid ProviderId,
    string DisplayName,
    string? Description,
    int ExperienceYears,
    IReadOnlyList<ProviderCategoryResponse> Categories,
    double ApproximateDistanceMeters)
{
    public string Availability { get; init; } = "Unknown";
    public bool IsAvailable { get; init; }
}

public sealed record ProviderSearchResult(
    Guid ProviderId,
    string DisplayName,
    string? Description,
    int ExperienceYears,
    bool IsAvailable,
    IReadOnlyList<ProviderCategoryResponse> Categories,
    double? ApproximateDistanceMeters,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public string Availability { get; init; } = "Unknown";
}
