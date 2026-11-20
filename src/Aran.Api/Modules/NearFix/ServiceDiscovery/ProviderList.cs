namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

internal enum ProviderListMode
{
    All,
    Within5Km,
    TopRated
}

internal sealed record ProviderListItem(Guid ProviderId, double? DistanceKm, decimal? Rating);

internal static class ProviderList
{
    public static IReadOnlyList<ProviderListItem> Create(
        Guid? categoryId,
        ResolvedServiceArea? serviceArea,
        IEnumerable<ProviderCandidate> providers,
        ProviderListMode mode)
    {
        var eligible = ProviderMatcher.Match(categoryId, serviceArea, providers)
            .Select(provider => new ProviderListItem(
                provider.ProviderId, ValidDistanceOrNull(provider.DistanceKm), provider.Rating));

        var results = mode switch
        {
            ProviderListMode.All => eligible,
            ProviderListMode.Within5Km => eligible.Where(provider => provider.DistanceKm is <= 5),
            ProviderListMode.TopRated => eligible.OrderByDescending(provider => provider.Rating),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown provider list mode.")
        };

        return results.ToArray();
    }

    private static double? ValidDistanceOrNull(double? distanceKm) =>
        distanceKm is double distance && double.IsFinite(distance) && distance >= 0 ? distance : null;
}
