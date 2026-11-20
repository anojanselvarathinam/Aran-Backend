using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Xunit;

namespace Aran.UnitTests;

public sealed class ProviderMatcherTests
{
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly Guid OtherCategoryId = Guid.NewGuid();
    private static readonly ResolvedServiceArea Area = new("area-a");
    private static readonly ResolvedServiceArea OtherArea = new("area-a-neighbor");

    [Fact]
    public void Match_ReturnsProviderWhoOffersCategoryAndCoversArea()
    {
        var eligible = new ProviderCandidate(Guid.NewGuid(),
            [OtherCategoryId, CategoryId], [OtherArea, new ResolvedServiceArea(Area.Key)]);
        var missesArea = CreateProvider(CategoryId, OtherArea);
        var missesCategory = CreateProvider(OtherCategoryId, Area);

        var matches = ProviderMatcher.Match(CategoryId, Area, [missesArea, eligible, missesCategory]);

        Assert.Same(eligible, Assert.Single(matches));
    }

    [Fact]
    public void Match_ExcludesProviderWhoOffersCategoryOutsideCoveredArea()
    {
        var provider = CreateProvider(CategoryId, OtherArea);

        Assert.Empty(ProviderMatcher.Match(CategoryId, Area, [provider]));
    }

    [Fact]
    public void Match_ExcludesProviderWhoCoversAreaButDoesNotOfferCategory()
    {
        var provider = CreateProvider(OtherCategoryId, Area);

        Assert.Empty(ProviderMatcher.Match(CategoryId, Area, [provider]));
    }

    [Fact]
    public void Match_ReturnsEmptyWhenNoProvidersMatch()
    {
        var provider = CreateProvider(OtherCategoryId, OtherArea);

        Assert.Empty(ProviderMatcher.Match(CategoryId, Area, [provider]));
        Assert.Empty(ProviderMatcher.Match(CategoryId, Area, []));
    }

    [Fact]
    public void Match_RejectsMissingCategoryId()
    {
        Assert.Throws<ArgumentNullException>("categoryId", () => ProviderMatcher.Match(null, Area, []));
    }

    [Fact]
    public void Match_RejectsEmptyCategoryId()
    {
        Assert.Throws<ArgumentException>("categoryId", () => ProviderMatcher.Match(Guid.Empty, Area, []));
    }

    [Fact]
    public void Match_RejectsMissingServiceArea()
    {
        Assert.Throws<ArgumentNullException>("serviceArea", () => ProviderMatcher.Match(CategoryId, null, []));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Match_RejectsEmptyServiceAreaKey(string key)
    {
        var area = new ResolvedServiceArea(key);

        Assert.Throws<ArgumentException>("serviceArea", () => ProviderMatcher.Match(CategoryId, area, []));
    }

    private static ProviderCandidate CreateProvider(Guid categoryId, ResolvedServiceArea area) =>
        new(Guid.NewGuid(), [categoryId], [area]);
}
