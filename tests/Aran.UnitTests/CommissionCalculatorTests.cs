using Aran.Api.Modules.NearFix.Commissions;
using Xunit;

namespace Aran.UnitTests;

public sealed class CommissionCalculatorTests
{
    public static TheoryData<decimal, decimal> MarginalRateCases => new()
    {
        { 0m, 0m },
        { 10_000m, 1_000m },
        { 12_000m, 1_300m },
        { 50_000m, 7_000m },
        { 60_000m, 9_000m },
        { 50_000.01m, 7_000.002m }
    };

    [Theory]
    [MemberData(nameof(MarginalRateCases))]
    public void Calculate_AppliesMarginalRatesWithoutSettlementRounding(decimal labor, decimal expected)
    {
        Assert.Equal(expected, CommissionCalculator.Calculate(labor));
    }

    [Fact]
    public void Calculate_RejectsNegativeLabor()
    {
        Assert.Throws<ArgumentOutOfRangeException>("eligibleLaborLkr", () => CommissionCalculator.Calculate(-0.01m));
    }
}
