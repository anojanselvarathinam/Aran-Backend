using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

public sealed class ServiceDiscoveryService : IServiceDiscoveryService
{
    private readonly AranDbContext _dbContext;
    private readonly IProviderService _providerService;

    public ServiceDiscoveryService(AranDbContext dbContext, IProviderService providerService)
    {
        _dbContext = dbContext;
        _providerService = providerService;
    }

    public async Task<IReadOnlyList<ServiceDiscoveryProviderResponse>> SearchAsync(
        ServiceDiscoverySearchRequest request,
        CancellationToken cancellationToken)
    {
        var results = await _providerService.SearchProvidersAsync(
            request.Keyword,
            request.CategoryId,
            request.IsAvailable,
            request.Latitude,
            request.Longitude,
            request.RadiusMeters,
            request.Page,
            request.PageSize,
            cancellationToken);

        return results.Select(provider => new ServiceDiscoveryProviderResponse(
            provider.ProviderId,
            provider.DisplayName,
            provider.Description,
            provider.ExperienceYears,
            provider.IsAvailable,
            provider.Categories,
            provider.ApproximateDistanceMeters)).ToList();
    }

    public async Task<IReadOnlyList<ServiceDiscoveryCategoryResponse>> GetCategoriesAsync(
        CancellationToken cancellationToken) => await _dbContext.ServiceCategories
            .AsNoTracking()
            .Where(category => category.IsActive)
            .OrderBy(category => category.Name)
            .ThenBy(category => category.CategoryId)
            .Select(category => new ServiceDiscoveryCategoryResponse(
                category.CategoryId,
                category.Name,
                _dbContext.ProviderCategories.Count(mapping =>
                    mapping.CategoryId == category.CategoryId
                    && mapping.Provider.IsActive
                    && mapping.Provider.VerificationStatus == ProviderVerificationStatus.Verified)))
            .ToListAsync(cancellationToken);
}
