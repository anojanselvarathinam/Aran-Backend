using System.Text.Json;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Xunit;

namespace Aran.UnitTests;

public sealed class ProviderProfileLookupTests
{
    private static readonly Guid ProviderId = Guid.NewGuid();
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly ResolvedServiceArea Area = new("area-a");

    [Fact]
    public void Find_ReturnsEligibleProfile()
    {
        var profile = ProviderProfileLookup.Find(ProviderId, CategoryId, Area, CreateInput());

        Assert.NotNull(profile);
        Assert.Equal(ProviderId, profile.ProviderId);
        Assert.Equal("Example Provider", profile.DisplayName);
        Assert.Equal(new[] { "Drain cleaning", "Leak repair" }, profile.OfferedServices);
        Assert.Equal(4.5m, profile.Rating);
        Assert.Equal(8, profile.YearsOfExperience);
    }

    [Fact]
    public void Find_ReturnsNullForUnknownProviderId()
    {
        Assert.Null(ProviderProfileLookup.Find(Guid.NewGuid(), CategoryId, Area, CreateInput()));
        Assert.Null(ProviderProfileLookup.Find(ProviderId, CategoryId, Area, null));
    }

    [Fact]
    public void Find_ReturnsNullForCategoryOrAreaMismatch()
    {
        var input = CreateInput();

        Assert.Null(ProviderProfileLookup.Find(ProviderId, Guid.NewGuid(), Area, input));
        Assert.Null(ProviderProfileLookup.Find(ProviderId, CategoryId, new ResolvedServiceArea("area-b"), input));
    }

    [Fact]
    public void Find_RejectsInvalidInputsEvenWhenProfileIsMissing()
    {
        Assert.Throws<ArgumentNullException>("providerId",
            () => ProviderProfileLookup.Find(null, CategoryId, Area, null));
        Assert.Throws<ArgumentException>("providerId",
            () => ProviderProfileLookup.Find(Guid.Empty, CategoryId, Area, null));
        Assert.Throws<ArgumentNullException>("categoryId",
            () => ProviderProfileLookup.Find(ProviderId, null, Area, null));
        Assert.Throws<ArgumentException>("categoryId",
            () => ProviderProfileLookup.Find(ProviderId, Guid.Empty, Area, null));
        Assert.Throws<ArgumentNullException>("serviceArea",
            () => ProviderProfileLookup.Find(ProviderId, CategoryId, null, null));
        Assert.Throws<ArgumentException>("serviceArea",
            () => ProviderProfileLookup.Find(ProviderId, CategoryId, new ResolvedServiceArea(" "), null));
    }

    [Fact]
    public void Find_SerializesOnlyAllowedPublicFields()
    {
        var profile = ProviderProfileLookup.Find(ProviderId, CategoryId, Area, CreateInput());

        AssertFields(profile, ["displayName", "offeredServices", "providerId", "rating", "yearsOfExperience"]);
    }

    [Fact]
    public void Find_LeavesUnknownRatingAndExperienceUnset()
    {
        var input = CreateInput(rating: null, yearsOfExperience: null);

        var profile = ProviderProfileLookup.Find(ProviderId, CategoryId, Area, input);

        Assert.NotNull(profile);
        Assert.Null(profile.Rating);
        Assert.Null(profile.YearsOfExperience);
        AssertFields(profile, ["displayName", "offeredServices", "providerId"]);
    }

    private static void AssertFields(ProviderProfile? profile, string[] expectedFields)
    {
        var json = JsonSerializer.SerializeToElement(profile, JsonSerializerOptions.Web);
        Assert.Equal(expectedFields, json.EnumerateObject().Select(property => property.Name).Order());
    }

    private static ProviderProfileInput CreateInput(decimal? rating = 4.5m, int? yearsOfExperience = 8)
    {
        var candidate = new ProviderCandidate(ProviderId, [CategoryId], [Area])
            { Rating = rating, DistanceKm = 2 };

        return new ProviderProfileInput(candidate, "Example Provider",
            ["Drain cleaning", "Leak repair"], yearsOfExperience);
    }
}
