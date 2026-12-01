using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed class NearFixPaymentTests
{
    private static readonly CommissionRates Rates = new(10m, 15m, 20m, Guid.Empty, DateTime.UnixEpoch);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5000, 500)]
    [InlineData(10000, 1000)]
    [InlineData(10001, 1000.15)]
    [InlineData(50000, 7000)]
    [InlineData(50001, 7000.20)]
    [InlineData(60000, 9000)]
    public void ProgressivePortionsUseTheirOwnRates(decimal labour, decimal expected)
        => Assert.Equal(expected, PaymentService.CalculateCommission(labour, Rates));

    [Fact]
    public void NegativeLabourIsRejected()
        => Assert.Throws<ArgumentOutOfRangeException>(() => PaymentService.CalculateCommission(-1, Rates));
}
