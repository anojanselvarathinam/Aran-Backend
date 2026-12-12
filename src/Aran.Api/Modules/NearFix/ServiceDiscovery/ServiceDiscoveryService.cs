using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

public sealed class ServiceDiscoveryService : IServiceDiscoveryService
{
    private readonly AranDbContext _dbContext;
    private readonly IProviderService _providerService;
    private readonly IProviderJobState _jobs;
    private readonly TimeProvider _clock;
    private readonly JobRatingService? _ratings;

    public ServiceDiscoveryService(AranDbContext dbContext, IProviderService providerService, IProviderJobState jobs,
        TimeProvider? clock = null, JobRatingService? ratings = null)
    {
        _dbContext = dbContext;
        _providerService = providerService;
        _jobs = jobs;
        _clock = clock ?? TimeProvider.System;
        _ratings = ratings;
    }

    public async Task<IReadOnlyList<ServiceDiscoveryProviderResponse>> SearchAsync(
        ServiceDiscoverySearchRequest request,
        CancellationToken cancellationToken)
    {
        // Without an explicit radius the customer's position is only used to report the
        // real distance: providers that have not saved coordinates yet are still listed.
        var distanceOnly = request.Latitude.HasValue && !request.RadiusMeters.HasValue;
        var results = await _providerService.SearchProvidersAsync(
            request.Keyword,
            request.CategoryId,
            request.IsAvailable,
            distanceOnly ? null : request.Latitude,
            distanceOnly ? null : request.Longitude,
            request.RadiusMeters,
            request.Page,
            request.PageSize,
            cancellationToken);
        if (distanceOnly)
        {
            var ids = results.Select(x => x.ProviderId).ToArray();
            var coordinates = await _dbContext.Providers.AsNoTracking()
                .Where(x => ids.Contains(x.ProviderId))
                .Select(x => new { x.ProviderId, x.Latitude, x.Longitude, x.ServiceRadiusKm })
                .ToDictionaryAsync(x => x.ProviderId, cancellationToken);
            var located = new List<ProviderSearchResult>();
            foreach (var result in results)
            {
                if (!coordinates.TryGetValue(result.ProviderId, out var point)
                    || point.Latitude is not { } lat || point.Longitude is not { } lng)
                {
                    located.Add(result);
                    continue;
                }
                var meters = ProviderService.HaversineDistanceMeters(request.Latitude!.Value,
                    request.Longitude!.Value, lat, lng);
                if (point.ServiceRadiusKm is { } radiusKm && radiusKm > 0 && meters > radiusKm * 1000d) continue;
                located.Add(result with { ApproximateDistanceMeters = Math.Round(meters / 100) * 100 });
            }
            results = located.OrderBy(x => x.Availability == "Busy")
                .ThenBy(x => x.ApproximateDistanceMeters ?? double.MaxValue).ToList();
        }

        var providerIds = results.Select(x => x.ProviderId).ToArray();
        var registrations = await _dbContext.ProviderServices.AsNoTracking()
            .Where(x => providerIds.Contains(x.ProviderId) && x.IsActive
                && x.Service.IsActive && x.Service.Category.IsActive)
            .OrderBy(x => x.Service.Name).ThenBy(x => x.ServiceId)
            .Select(x => new { x.ProviderId, Price = new ServiceDiscoveryLabourPrice(
                x.ServiceId, x.Service.Name, x.Service.FixedLabourChargeLkr, x.Service.LabourPriceVersionId) })
            .ToArrayAsync(cancellationToken);
        var servicesByProvider = registrations.GroupBy(x => x.ProviderId)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<ServiceDiscoveryLabourPrice>)x.Select(y => y.Price).ToArray());
        var response = new List<ServiceDiscoveryProviderResponse>(results.Count);
        foreach (var provider in results)
        {
            response.Add(new ServiceDiscoveryProviderResponse(
                provider.ProviderId,
                provider.DisplayName,
                provider.Description,
                provider.ExperienceYears,
                provider.IsAvailable,
                provider.Categories,
                provider.ApproximateDistanceMeters) { Availability = provider.Availability,
                    Services = servicesByProvider.GetValueOrDefault(provider.ProviderId, []),
                    Rating = _ratings is null ? null
                        : await _ratings.ProviderSummaryAsync(provider.ProviderId, cancellationToken) });
        }
        return response;
    }

    public async Task<IReadOnlyList<ServiceDiscoveryCategoryResponse>> GetCategoriesAsync(
        CancellationToken cancellationToken)
    {
        var categories = await _dbContext.ServiceCategories
            .AsNoTracking()
            .Where(category => category.IsActive)
            .OrderBy(category => category.Name)
            .ThenBy(category => category.CategoryId)
            .ToListAsync(cancellationToken);
        var memberships = await _dbContext.ProviderCategories.AsNoTracking()
            .Where(x => x.ServiceCategory.IsActive && x.Provider.IsActive
                && x.Provider.VerificationStatus == ProviderVerificationStatus.Verified)
            .Select(x => new { x.CategoryId, x.ProviderId, x.Provider.IsAvailable })
            .ToListAsync(cancellationToken);
        var eligible = new HashSet<Guid>();
        foreach (var group in memberships.GroupBy(x => x.ProviderId))
        {
            var state = await _jobs.ReadAsync(group.Key, cancellationToken);
            var schedule = await _dbContext.ProviderSchedules.AsNoTracking().SingleOrDefaultAsync(x => x.ProviderId == group.Key, cancellationToken);
            if (state.IsKnown && state.ActiveJobId != Guid.Empty
                && (state.ActiveJobId.HasValue || (group.First().IsAvailable && ProviderScheduleService.IsAvailable(schedule, _clock.GetUtcNow()))))
                eligible.Add(group.Key);
        }
        var counts = memberships.Where(x => eligible.Contains(x.ProviderId))
            .GroupBy(x => x.CategoryId).ToDictionary(x => x.Key, x => x.Count());
        return categories.Select(x => new ServiceDiscoveryCategoryResponse(x.CategoryId, x.Name,
            counts.GetValueOrDefault(x.CategoryId))).ToArray();
    }
}
