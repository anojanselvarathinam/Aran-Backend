using Aran.Api.Modules.RescueLink.Common;

namespace Aran.UnitTests.Common;

public class RescueLinkQueryRulesTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(50, true)]
    [InlineData(200, true)]
    [InlineData(0, false)]
    [InlineData(201, false)]
    public void TryNormalizePaging_EnforcesBounds(int? take, bool expectedOk)
    {
        var ok = RescueLinkQueryRules.TryNormalizePaging(take, out var size, out var error);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Null(error);
            Assert.Equal(take ?? RescueLinkQueryRules.DefaultPageSize, size);
        }
        else Assert.NotNull(error);
    }

    [Fact]
    public void HasPartialCoordinates_DetectsMismatchedPair()
    {
        Assert.True(RescueLinkQueryRules.HasPartialCoordinates(6.9, null));
        Assert.True(RescueLinkQueryRules.HasPartialCoordinates(null, 79.8));
        Assert.False(RescueLinkQueryRules.HasPartialCoordinates(6.9, 79.8));
        Assert.False(RescueLinkQueryRules.HasPartialCoordinates(null, null));
    }

    [Fact]
    public void ValidateDateRange_RequiresFromBeforeTo()
    {
        var from = DateTimeOffset.Parse("2026-02-01T00:00:00Z");
        var to = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        Assert.NotNull(RescueLinkQueryRules.ValidateDateRange(from, to));
        Assert.Null(RescueLinkQueryRules.ValidateDateRange(to, from));
    }
}
