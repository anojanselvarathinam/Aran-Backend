using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Xunit;

namespace Aran.UnitTests;

public sealed class ProviderListTests
{
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly Guid OtherCategoryId = Guid.NewGuid();
    private static readonly ResolvedServiceArea Area = new("area-a");
    private static readonly ResolvedServiceArea OtherArea = new("area-b");

    [Theory]
    [InlineData("All")]
    [InlineData("Within5Km")]
    [InlineData("TopRated")]
    public void Create_ExcludesIneligibleProvidersInEveryMode(string modeName)
    {
        var mode = Enum.Parse<ProviderListMode>(modeName);
        var eligible = Candidate(distanceKm: 5, rating: 2);
        var wrongCategory = new ProviderCandidate(Guid.NewGuid(), [OtherCategoryId], [Area])
            { DistanceKm = 1, Rating = 5 };
        var wrongArea = new ProviderCandidate(Guid.NewGuid(), [CategoryId], [OtherArea])
            { DistanceKm = 1, Rating = 5 };

        var results = ProviderList.Create(CategoryId, Area, [wrongCategory, eligible, wrongArea], mode);

        Assert.Equal(eligible.ProviderId, Assert.Single(results).ProviderId);
        Assert.Empty(ProviderList.Create(CategoryId, Area, [wrongCategory, wrongArea], mode));
    }

    [Fact]
    public void Create_AllRetainsProvidersWithMissingDistanceOrRatingInInputOrder()
    {
        var missingDistance = Candidate(rating: 5);
        var missingRating = Candidate(distanceKm: 7);
        var missingBoth = Candidate();

        var results = ProviderList.Create(CategoryId, Area,
            [missingDistance, missingRating, missingBoth], ProviderListMode.All);

        Assert.Collection(results,
            item => Assert.Equal(new ProviderListItem(missingDistance.ProviderId, null, 5), item),
            item => Assert.Equal(new ProviderListItem(missingRating.ProviderId, 7, null), item),
            item => Assert.Equal(new ProviderListItem(missingBoth.ProviderId, null, null), item));
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(5.0, true)]
    [InlineData(5.00001, false)]
    [InlineData(null, false)]
    [InlineData(-0.01, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    [InlineData(double.NegativeInfinity, false)]
    public void Create_Within5KmUsesUnroundedFiniteDistancesInRange(double? distanceKm, bool included)
    {
        var provider = Candidate(distanceKm: distanceKm);

        var results = ProviderList.Create(CategoryId, Area, [provider], ProviderListMode.Within5Km);

        if (included)
            Assert.Equal(new ProviderListItem(provider.ProviderId, distanceKm, null), Assert.Single(results));
        else
            Assert.Empty(results);
    }

    [Fact]
    public void Create_TopRatedSortsDescendingWithStableTiesAndUnratedProvidersLast()
    {
        var firstUnrated = Candidate();
        var lowerRated = Candidate(rating: 1);
        var firstTopRated = Candidate(rating: 4.5m);
        var secondUnrated = Candidate();
        var secondTopRated = Candidate(rating: 4.5m);

        var results = ProviderList.Create(CategoryId, Area,
            [firstUnrated, lowerRated, firstTopRated, secondUnrated, secondTopRated],
            ProviderListMode.TopRated);

        Assert.Equal(
            new[] { firstTopRated.ProviderId, secondTopRated.ProviderId, lowerRated.ProviderId,
                firstUnrated.ProviderId, secondUnrated.ProviderId },
            results.Select(provider => provider.ProviderId));
    }

    private static ProviderCandidate Candidate(double? distanceKm = null, decimal? rating = null) =>
        new(Guid.NewGuid(), [CategoryId], [Area]) { DistanceKm = distanceKm, Rating = rating };
}
