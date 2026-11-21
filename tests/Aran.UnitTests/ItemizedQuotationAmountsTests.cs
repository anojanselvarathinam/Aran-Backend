using Aran.Api.Modules.NearFix.Quotations;
using Xunit;

namespace Aran.UnitTests;

public sealed class ItemizedQuotationAmountsTests
{
    [Fact]
    public void PreservesExplicitZeroAndSeparateAmounts()
    {
        var amounts = new ItemizedQuotationAmounts(0m, 180.25m, 600.0001m);

        Assert.Equal(0m, amounts.Labor);
        Assert.Equal(180.25m, amounts.InspectionFee);
        Assert.Equal(600.0001m, amounts.MaterialsOrParts);
        Assert.Equal(780.2501m, amounts.Total);
        Assert.Equal(0m, new ItemizedQuotationAmounts(0m, 0m, 0m).Total);
    }

    [Theory]
    [InlineData(-1, 0, 0, "labor")]
    [InlineData(0, -1, 0, "inspectionFee")]
    [InlineData(0, 0, -1, "materialsOrParts")]
    public void RejectsNegativeComponents(int labor, int inspectionFee, int materialsOrParts, string parameter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(parameter,
            () => new ItemizedQuotationAmounts(labor, inspectionFee, materialsOrParts));
    }

    [Fact]
    public void SumsFractionalAmountsExactly()
    {
        var amounts = new ItemizedQuotationAmounts(1000.125m, 180.0025m, 2000.00001m);

        Assert.Equal(1000.125m, amounts.Labor);
        Assert.Equal(180.0025m, amounts.InspectionFee);
        Assert.Equal(2000.00001m, amounts.MaterialsOrParts);
        Assert.Equal(3180.12751m, amounts.Total);
    }

    [Fact]
    public void AcceptsExactMaximumTotalWithoutIntermediateRounding()
    {
        var amounts = new ItemizedQuotationAmounts(decimal.MaxValue - 1m, 0.5m, 0.5m);

        Assert.Equal(decimal.MaxValue, amounts.Total);
    }

    [Fact]
    public void RejectsOverflowAndTotalsThatWouldLosePrecision()
    {
        Assert.Throws<OverflowException>(() => new ItemizedQuotationAmounts(decimal.MaxValue, 1m, 0m));
        Assert.Throws<OverflowException>(() => new ItemizedQuotationAmounts(decimal.MaxValue, 0.01m, 0m));
        Assert.Throws<OverflowException>(() => new ItemizedQuotationAmounts(decimal.MaxValue - 1m, 0.01m, 0m));
    }
}
