using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;

namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

public sealed class ServiceDiscoverySearchRequest : IValidatableObject
{
    [StringLength(100)]
    public string? Keyword { get; init; }

    public Guid? CategoryId { get; init; }

    [Range(-90, 90)]
    public double? Latitude { get; init; }

    [Range(-180, 180)]
    public double? Longitude { get; init; }

    [Range(double.Epsilon, ProviderService.MaximumNearbyRadiusMeters)]
    public double? RadiusMeters { get; init; }

    public bool? IsAvailable { get; init; }

    [Range(1, ProviderService.MaximumPageNumber)]
    public int Page { get; init; } = 1;

    [Range(1, ProviderService.MaximumPageSize)]
    public int PageSize { get; init; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (CategoryId == Guid.Empty)
        {
            yield return new ValidationResult("Category ID must be a non-empty UUID.", [nameof(CategoryId)]);
        }

        if (Latitude.HasValue != Longitude.HasValue)
        {
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(Latitude), nameof(Longitude)]);
        }

        if (RadiusMeters.HasValue && !Latitude.HasValue)
        {
            yield return new ValidationResult("A radius requires latitude and longitude.", [nameof(RadiusMeters)]);
        }

        if (Latitude.HasValue && !double.IsFinite(Latitude.Value)
            || Longitude.HasValue && !double.IsFinite(Longitude.Value)
            || RadiusMeters.HasValue && !double.IsFinite(RadiusMeters.Value))
        {
            yield return new ValidationResult("Location and radius values must be finite numbers.");
        }
    }
}

public sealed record ServiceDiscoveryProviderResponse(
    Guid ProviderId,
    string DisplayName,
    string? Description,
    int ExperienceYears,
    bool IsAvailable,
    IReadOnlyList<ProviderCategoryResponse> Categories,
    double? ApproximateDistanceMeters)
{
    public string Availability { get; init; } = "Unknown";
    public IReadOnlyList<ServiceDiscoveryLabourPrice> Services { get; init; } = [];
    public RatingSummary? Rating { get; init; }
}

public sealed record ServiceDiscoveryLabourPrice(Guid ServiceId, string Name,
    decimal? FixedLabourChargeLkr, Guid? LabourPriceVersionId);

public sealed record ServiceDiscoveryCategoryResponse(
    Guid CategoryId,
    string Name,
    int EligibleProviderCount);
