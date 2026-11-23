namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

public interface IServiceDiscoveryService
{
    Task<IReadOnlyList<ServiceDiscoveryProviderResponse>> SearchAsync(
        ServiceDiscoverySearchRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ServiceDiscoveryCategoryResponse>> GetCategoriesAsync(
        CancellationToken cancellationToken);
}
