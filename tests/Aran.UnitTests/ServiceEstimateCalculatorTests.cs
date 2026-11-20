using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Xunit;

namespace Aran.UnitTests;

public sealed class ServiceEstimateCalculatorTests
{
    private const string ServiceName = "Leak repair";
    private static readonly Guid ProviderId = Guid.NewGuid();
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly ResolvedServiceArea Area = new("area-a");

    [Fact]
    public void Calculate_ReturnsItemizedLkrEstimateAndTotal()
    {
        var result = Calculate(new ServiceEstimatePrices(1000m, 180m, 2000m));

        Assert.Equal(ServiceEstimateStatus.Available, result.Status);
        Assert.Equal(new ServiceEstimate(1000m, 180m, 2000m, 3180m), result.Estimate);
        Assert.Equal("LKR", result.Estimate!.Currency);
    }

    [Fact]
    public void Calculate_KeepsExplicitZeroAmounts()
    {
        var result = Calculate(new ServiceEstimatePrices(0m, 180.25m, 0m));

        Assert.Equal(ServiceEstimateStatus.Available, result.Status);
        Assert.Equal(new ServiceEstimate(0m, 180.25m, 0m, 180.25m), result.Estimate);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(null, -1, 0)]
    public void Calculate_RejectsNegativeAmounts(int? labor, int? inspection, int? parts)
    {
        var prices = new ServiceEstimatePrices(labor, inspection, parts);

        Assert.Throws<ArgumentOutOfRangeException>("prices", () => Calculate(prices));
    }

    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData(0, null, 0)]
    [InlineData(0, 0, null)]
    public void Calculate_ReturnsUnavailableWhenAnAmountIsUnknown(int? labor, int? inspection, int? parts)
    {
        var result = Calculate(new ServiceEstimatePrices(labor, inspection, parts));

        Assert.Equal(ServiceEstimateStatus.PricingUnavailable, result.Status);
        Assert.Null(result.Estimate);
    }

    [Fact]
    public void Calculate_ReturnsUnavailableWhenPricingIsMissing()
    {
        var result = Calculate(null);

        Assert.Equal(ServiceEstimateStatus.PricingUnavailable, result.Status);
        Assert.Null(result.Estimate);
    }

    [Fact]
    public void Calculate_DoesNotEstimateForIneligibleProvider()
    {
        var prices = new ServiceEstimatePrices(1000m, 180m, 2000m);
        var profile = CreateProfile();

        var wrongProvider = ServiceEstimateCalculator.Calculate(
            Guid.NewGuid(), CategoryId, Area, ServiceName, profile, prices);
        var wrongCategory = ServiceEstimateCalculator.Calculate(
            ProviderId, Guid.NewGuid(), Area, ServiceName, profile, prices);
        var wrongArea = ServiceEstimateCalculator.Calculate(
            ProviderId, CategoryId, new ResolvedServiceArea("area-b"), ServiceName, profile, prices);

        Assert.All(new[] { wrongProvider, wrongCategory, wrongArea }, result =>
        {
            Assert.Equal(ServiceEstimateStatus.ProviderIneligible, result.Status);
            Assert.Null(result.Estimate);
        });
    }

    [Fact]
    public void Calculate_DoesNotEstimateForServiceTheProviderDoesNotOffer()
    {
        var result = ServiceEstimateCalculator.Calculate(
            ProviderId, CategoryId, Area, "Drain cleaning", CreateProfile(), new ServiceEstimatePrices(0m, 0m, 0m));

        Assert.Equal(ServiceEstimateStatus.ServiceNotOffered, result.Status);
        Assert.Null(result.Estimate);
    }

    private static ServiceEstimateResult Calculate(ServiceEstimatePrices? prices) =>
        ServiceEstimateCalculator.Calculate(ProviderId, CategoryId, Area, ServiceName, CreateProfile(), prices);

    private static ProviderProfileInput CreateProfile() =>
        new(new ProviderCandidate(ProviderId, [CategoryId], [Area]), "Example Provider", [ServiceName]);
}
