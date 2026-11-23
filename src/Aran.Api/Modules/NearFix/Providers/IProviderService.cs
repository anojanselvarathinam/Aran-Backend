namespace Aran.Api.Modules.NearFix.Providers;

public interface IProviderService
{
    Task<IReadOnlyList<ProviderResponse>> GetProvidersAsync(
        int page,
        int pageSize,
        Guid? categoryId,
        CancellationToken cancellationToken);

    Task<ProviderResponse?> GetProviderByIdAsync(Guid providerId, CancellationToken cancellationToken);

    Task<IReadOnlyList<NearbyProviderResponse>> GetNearbyProvidersAsync(
        double latitude,
        double longitude,
        double radiusMeters,
        int page,
        int pageSize,
        Guid? categoryId,
        CancellationToken cancellationToken);
}
