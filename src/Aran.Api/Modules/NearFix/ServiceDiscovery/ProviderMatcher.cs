namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

/// <summary>
/// Provisional matching input. The key identifies an area already resolved by the caller
/// and uses the same exact, case-sensitive value as the provider's coverage data.
/// </summary>
internal sealed record ResolvedServiceArea(string Key);

/// <summary>
/// Provider eligibility data supplied by the caller for matching.
/// </summary>
internal sealed record ProviderCandidate(
    Guid ProviderId,
    IReadOnlyCollection<Guid> CategoryIds,
    IReadOnlyCollection<ResolvedServiceArea> CoveredAreas)
{
    // Provisional metrics supplied by the caller when available.
    public double? DistanceKm { get; init; }
    public decimal? Rating { get; init; }
}

internal static class ProviderMatcher
{
    public static IReadOnlyList<ProviderCandidate> Match(
        Guid? categoryId,
        ResolvedServiceArea? serviceArea,
        IEnumerable<ProviderCandidate> providers)
    {
        ArgumentNullException.ThrowIfNull(categoryId);
        if (categoryId.Value == Guid.Empty)
            throw new ArgumentException("Category ID is required.", nameof(categoryId));

        ArgumentNullException.ThrowIfNull(serviceArea);
        if (string.IsNullOrWhiteSpace(serviceArea.Key))
            throw new ArgumentException("A resolved service area key is required.", nameof(serviceArea));

        ArgumentNullException.ThrowIfNull(providers);

        return providers
            .Where(provider => provider.CategoryIds.Contains(categoryId.Value)
                && provider.CoveredAreas.Any(area => area == serviceArea))
            .ToArray();
    }
}
