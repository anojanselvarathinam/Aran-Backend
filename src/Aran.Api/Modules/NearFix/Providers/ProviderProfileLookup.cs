using System.Text.Json.Serialization;
using Aran.Api.Modules.NearFix.ServiceDiscovery;

namespace Aran.Api.Modules.NearFix.Providers;

/// <summary>
/// Provisional profile data supplied by the caller for the selected provider.
/// Offered services are public display labels. Production profile retrieval is deferred.
/// </summary>
internal sealed record ProviderProfileInput(
    ProviderCandidate Candidate,
    string DisplayName,
    IReadOnlyList<string> OfferedServices,
    int? YearsOfExperience = null);

internal sealed record ProviderProfile(
    Guid ProviderId,
    string DisplayName,
    IReadOnlyList<string> OfferedServices,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Rating,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? YearsOfExperience);

internal static class ProviderProfileLookup
{
    /// <summary>
    /// Returns null for a valid lookup with no eligible profile. Invalid lookup inputs throw.
    /// </summary>
    public static ProviderProfile? Find(
        Guid? providerId,
        Guid? categoryId,
        ResolvedServiceArea? serviceArea,
        ProviderProfileInput? profile)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId.Value == Guid.Empty)
            throw new ArgumentException("Provider ID is required.", nameof(providerId));

        var eligible = ProviderMatcher.Match(categoryId, serviceArea,
            profile is not null && profile.Candidate.ProviderId == providerId.Value ? [profile.Candidate] : []);

        if (eligible.Count == 0 || profile is null)
            return null;

        var candidate = eligible[0];
        return new ProviderProfile(candidate.ProviderId, profile.DisplayName,
            profile.OfferedServices.ToArray(), candidate.Rating, profile.YearsOfExperience);
    }
}
