using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderService : IProviderService
{
    private const double EarthRadiusMeters = 6_371_000;
    public const int MaximumPageSize = 100;
    public const int MaximumPageNumber = 1_000_000;
    public const double MaximumNearbyRadiusMeters = 100_000;

    private readonly AranDbContext _dbContext;

    private readonly IProviderJobState _jobs;
    private readonly JobRatingService? _ratings;
    private readonly TimeProvider _clock;

    public ProviderService(AranDbContext dbContext, IProviderJobState jobs, JobRatingService? ratings = null, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _jobs = jobs;
        _ratings = ratings;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<ProviderResponse>> GetProvidersAsync(
        int page,
        int pageSize,
        Guid? categoryId,
        CancellationToken cancellationToken)
    {
        var providers = await SearchProvidersAsync(null, categoryId, null, null, null, null,
            page, pageSize, cancellationToken);
        var result = providers.Select(provider => new ProviderResponse(
            provider.ProviderId,
            provider.DisplayName,
            provider.Description,
            provider.ExperienceYears,
            ProviderVerificationStatus.Verified,
            provider.IsAvailable,
            provider.Categories,
            provider.CreatedAt,
            provider.UpdatedAt) { Availability = provider.Availability }).ToList();
        if (_ratings is not null)
            for (var i = 0; i < result.Count; i++)
                result[i] = result[i] with
                { Rating = await _ratings.ProviderSummaryAsync(result[i].ProviderId, cancellationToken) };
        return result;
    }

    public async Task<ProviderResponse?> GetProviderByIdAsync(
        Guid providerId,
        CancellationToken cancellationToken)
    {
        var provider = await PublicProviders()
            .Include(item => item.Categories)
                .ThenInclude(mapping => mapping.ServiceCategory)
            .SingleOrDefaultAsync(item => item.ProviderId == providerId, cancellationToken);

        if (provider is null) return null;
        var state = ProviderAvailabilityState.Resolve(provider, await _jobs.ReadAsync(providerId, cancellationToken));
        if (state == "Available" && !await ScheduleAllowsAsync(providerId, cancellationToken)) state = "Offline";
        return ToResponse(provider) with { IsAvailable = state == "Available", Availability = state,
            Rating = _ratings is null ? null : await _ratings.ProviderSummaryAsync(providerId, cancellationToken),
            ServiceArea = await ProviderRegisteredCentre.DistrictAsync(_dbContext, provider, cancellationToken) };
    }

    public async Task<ProviderContactResponse?> GetProviderContactAsync(
        Guid providerId,
        CancellationToken cancellationToken)
    {
        var contact = await PublicProviders()
            .Where(provider => provider.ProviderId == providerId)
            .Join(_dbContext.UserProfiles.AsNoTracking(), provider => provider.UserId, profile => profile.UserId,
                (provider, profile) => new { provider.ProviderId, provider.DisplayName, profile.MobileNumber })
            .SingleOrDefaultAsync(cancellationToken);
        return contact is null || string.IsNullOrWhiteSpace(contact.MobileNumber)
            ? null
            : new ProviderContactResponse(contact.ProviderId, contact.DisplayName, contact.MobileNumber.Trim());
    }

    public async Task<IReadOnlyList<NearbyProviderResponse>> GetNearbyProvidersAsync(
        double latitude,
        double longitude,
        double radiusMeters,
        int page,
        int pageSize,
        Guid? categoryId,
        CancellationToken cancellationToken)
    {
        var providers = await SearchProvidersAsync(null, categoryId, null, latitude, longitude,
            radiusMeters, page, pageSize, cancellationToken);
        return providers.Select(provider => new NearbyProviderResponse(
            provider.ProviderId,
            provider.DisplayName,
            provider.Description,
            provider.ExperienceYears,
            provider.Categories,
            provider.ApproximateDistanceMeters!.Value) { Availability = provider.Availability, IsAvailable = provider.IsAvailable }).ToList();
    }

    public async Task<IReadOnlyList<ProviderSearchResult>> SearchProvidersAsync(
        string? keyword,
        Guid? categoryId,
        bool? isAvailable,
        double? latitude,
        double? longitude,
        double? radiusMeters,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ValidatePaging(page, pageSize);
        ValidateCategoryId(categoryId);
        ValidateSearchLocation(latitude, longitude, radiusMeters);

        var normalizedKeyword = string.IsNullOrWhiteSpace(keyword)
            ? null
            : keyword.Trim().ToLowerInvariant();

        // Category names use a nondeterministic (case-insensitive) collation, which PostgreSQL
        // rejects in LIKE. The category table is small, so match names in memory and filter by id.
        var keywordCategoryIds = normalizedKeyword == null
            ? new List<Guid>()
            : (await _dbContext.ServiceCategories.AsNoTracking().Where(category => category.IsActive)
                    .Select(category => new { category.CategoryId, category.Name }).ToListAsync(cancellationToken))
                .Where(category => category.Name.ToLowerInvariant().Contains(normalizedKeyword))
                .Select(category => category.CategoryId).ToList();

        var query = PublicProviders()
            .Where(provider => categoryId == null || provider.Categories.Any(mapping =>
                mapping.CategoryId == categoryId && mapping.ServiceCategory.IsActive))
            .Where(provider => normalizedKeyword == null
                || provider.DisplayName.ToLower().Contains(normalizedKeyword)
                || provider.Categories.Any(mapping => keywordCategoryIds.Contains(mapping.CategoryId)))
            .Include(provider => provider.Categories)
                .ThenInclude(mapping => mapping.ServiceCategory);

        var candidates = await query.ToListAsync(cancellationToken);
        // With a customer location each provider is placed at their registered centre: their own
        // stored one, or (for an older approval without one) their approved application's district.
        var approvedDistricts = latitude.HasValue
            ? await ProviderRegisteredCentre.ApprovedDistrictsAsync(_dbContext,
                candidates.Where(x => x.Latitude is null && x.Longitude is null).Select(x => x.UserId).ToArray(),
                cancellationToken)
            : new Dictionary<Guid, string?>();
        var eligible = new List<(Provider Provider, string Status, double? Distance)>();
        foreach (var provider in candidates)
        {
            ProviderRegisteredCentre.Centre? centre = null;
            if (latitude.HasValue)
            {
                centre = ProviderRegisteredCentre.Stored(provider)
                    ?? ProviderRegisteredCentre.FromDistrict(provider, approvedDistricts.GetValueOrDefault(provider.UserId));
                if (centre is null) continue;
            }
            var status = ProviderAvailabilityState.Resolve(provider, await _jobs.ReadAsync(provider.ProviderId, cancellationToken));
            if (status == "Available" && !await ScheduleAllowsAsync(provider.ProviderId, cancellationToken)) status = "Offline";
            // Every approved provider is listed in their category and area, Offline ones included
            // (labelled, after Available and Busy). Only an Available provider can be booked:
            // BookingService still enforces that. An unknown job state is never listed.
            if (status is not ("Available" or "Busy" or "Offline") || (isAvailable.HasValue && isAvailable.Value != (status == "Available"))) continue;
            double? distance = centre is { } c ? HaversineDistanceMeters(latitude!.Value, longitude!.Value,
                c.Latitude, c.Longitude) : null;
            if (distance.HasValue && (distance.Value > centre!.Value.RadiusKm * 1000d
                || (radiusMeters.HasValue && distance.Value > radiusMeters.Value))) continue;
            eligible.Add((provider, status, distance));
        }
        return eligible.OrderBy(x => x.Status switch { "Available" => 0, "Busy" => 1, _ => 2 }).ThenBy(x => x.Distance)
            .ThenBy(x => x.Provider.DisplayName).ThenBy(x => x.Provider.ProviderId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => ToSearchResult(x.Provider, x.Distance.HasValue ? Math.Round(x.Distance.Value / 100) * 100 : null)
                with { IsAvailable = x.Status == "Available", Availability = x.Status }).ToList();
    }
    public static double HaversineDistanceMeters(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        var lat1 = DegreesToRadians(latitude1);
        var lat2 = DegreesToRadians(latitude2);
        var deltaLatitude = DegreesToRadians(latitude2 - latitude1);
        var deltaLongitude = DegreesToRadians(longitude2 - longitude1);

        var a = Math.Pow(Math.Sin(deltaLatitude / 2), 2)
            + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(deltaLongitude / 2), 2);
        a = Math.Clamp(a, 0, 1);
        var centralAngle = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return EarthRadiusMeters * centralAngle;
    }

    private IQueryable<Provider> PublicProviders() => _dbContext.Providers
        .AsNoTracking()
        .Where(provider => provider.IsActive
            && provider.VerificationStatus == ProviderVerificationStatus.Verified);

    private async Task<bool> ScheduleAllowsAsync(Guid id, CancellationToken ct) =>
        ProviderScheduleService.IsAvailable(await _dbContext.ProviderSchedules.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProviderId == id, ct), _clock.GetUtcNow());

    private static ProviderResponse ToResponse(Provider provider) => new(
        provider.ProviderId,
        provider.DisplayName,
        provider.Description,
        provider.ExperienceYears,
        provider.VerificationStatus,
        provider.IsAvailable,
        ActiveCategories(provider),
        provider.CreatedAt,
        provider.UpdatedAt);

    private static ProviderSearchResult ToSearchResult(Provider provider, double? distanceMeters) => new(
        provider.ProviderId,
        provider.DisplayName,
        provider.Description,
        provider.ExperienceYears,
        provider.IsAvailable,
        ActiveCategories(provider),
        distanceMeters,
        provider.CreatedAt,
        provider.UpdatedAt);

    private static IReadOnlyList<ProviderCategoryResponse> ActiveCategories(Provider provider) => provider.Categories
        .Where(mapping => mapping.ServiceCategory.IsActive)
        .OrderBy(mapping => mapping.ServiceCategory.Name)
        .ThenBy(mapping => mapping.CategoryId)
        .Select(mapping => new ProviderCategoryResponse(mapping.CategoryId, mapping.ServiceCategory.Name))
        .ToList();

    private static void ValidateCoordinates(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), "Latitude must be between -90 and 90.");
        }

        if (!double.IsFinite(longitude) || longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(longitude), "Longitude must be between -180 and 180.");
        }
    }

    private static void ValidateSearchLocation(double? latitude, double? longitude, double? radiusMeters)
    {
        if (latitude.HasValue != longitude.HasValue)
        {
            throw new ArgumentException("Latitude and longitude must be supplied together.");
        }

        if (latitude.HasValue)
        {
            ValidateCoordinates(latitude.Value, longitude!.Value);
        }

        if (radiusMeters.HasValue)
        {
            if (!latitude.HasValue)
            {
                throw new ArgumentException("A radius requires a search location.");
            }

            if (!double.IsFinite(radiusMeters.Value) || radiusMeters.Value <= 0
                || radiusMeters.Value > MaximumNearbyRadiusMeters)
            {
                throw new ArgumentOutOfRangeException(nameof(radiusMeters),
                    $"Radius must be greater than 0 and no more than {MaximumNearbyRadiusMeters} meters.");
            }
        }
    }

    private static void ValidatePaging(int page, int pageSize)
    {
        if (page is < 1 or > MaximumPageNumber)
        {
            throw new ArgumentOutOfRangeException(nameof(page), $"Page must be between 1 and {MaximumPageNumber}.");
        }

        if (pageSize is < 1 or > MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), $"Page size must be between 1 and {MaximumPageSize}.");
        }
    }

    private static void ValidateCategoryId(Guid? categoryId)
    {
        if (categoryId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(categoryId), "Category ID must be a non-empty UUID.");
        }
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
}
