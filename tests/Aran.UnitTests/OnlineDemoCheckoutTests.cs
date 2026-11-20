using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Xunit;

namespace Aran.UnitTests;

public sealed class OnlineDemoCheckoutTests
{
    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        Status = BookingStatus.WorkFinished
    };

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);

    [Fact]
    public void Run_ReturnsAmountFreeSimulatedResultAndPreservesBookingState()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);
        var summaryBefore = BookingProgressService.Read(_booking, Customer);

        var result = OnlineDemoCheckout.Run(_booking, Customer);

        Assert.NotNull(result);
        Assert.Equal(_booking.Id, result.BookingId);
        Assert.Equal("Simulated", result.Status);
        AssertState(BookingStatus.WorkFinished, PaymentMethod.OnlineDemo);
        Assert.Equal(summaryBefore, BookingProgressService.Read(_booking, Customer));

        var json = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
        Assert.Equal(new[] { "bookingId", "status" }, json.EnumerateObject().Select(property => property.Name).Order());
    }

    [Fact]
    public void Run_SkipsCashAndProducesNoResult()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);

        Assert.Null(OnlineDemoCheckout.Run(_booking, Customer));
        AssertState(BookingStatus.WorkFinished, PaymentMethod.Cash);
    }

    [Fact]
    public void Run_RejectsMissingMethodAndPreservesBookingState()
    {
        Assert.Throws<InvalidOperationException>(() => OnlineDemoCheckout.Run(_booking, Customer));
        AssertState(BookingStatus.WorkFinished, null);
    }

    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.ProviderConfirmed)]
    [InlineData(BookingStatus.OnTheWay)]
    [InlineData("completed")]
    public void Run_RejectsIncorrectStatusAndPreservesBookingState(string status)
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);
        _booking.Status = status;

        Assert.Throws<InvalidOperationException>(() => OnlineDemoCheckout.Run(_booking, Customer));
        AssertState(status, PaymentMethod.OnlineDemo);
    }

    [Fact]
    public void Run_DeniesUnrelatedCustomersAndActorsInTheWrongRole()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);
        BookingActor[] denied =
        [
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(Customer.Id, BookingActorRole.Provider),
            new(_booking.ProviderId, BookingActorRole.Provider)
        ];

        Assert.All(denied, actor =>
        {
            Assert.Throws<UnauthorizedAccessException>(() => OnlineDemoCheckout.Run(_booking, actor));
            AssertState(BookingStatus.WorkFinished, PaymentMethod.OnlineDemo);
        });
    }

    private void AssertState(string expectedStatus, PaymentMethod? expectedMethod)
    {
        Assert.Equal(expectedStatus, _booking.Status);
        Assert.Equal(expectedMethod, _booking.SelectedPaymentMethod);
    }
}
