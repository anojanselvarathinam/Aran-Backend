using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Xunit;

namespace Aran.UnitTests;

public sealed class PaymentMethodSelectionTests
{
    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        Status = BookingStatus.WorkFinished
    };

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);

    [Fact]
    public void Select_AcceptsBothMethodsAndKeepsWorkFinishedStatus()
    {
        var before = BookingProgressService.Read(_booking, Customer);
        Assert.Null(_booking.SelectedPaymentMethod);

        foreach (var method in new[] { PaymentMethod.Cash, PaymentMethod.OnlineDemo })
        {
            PaymentMethodSelection.Select(_booking, Customer, method);

            Assert.Equal(method, _booking.SelectedPaymentMethod);
            Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
            Assert.Equal(before, BookingProgressService.Read(_booking, Customer));
        }
    }

    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.ProviderConfirmed)]
    [InlineData(BookingStatus.OnTheWay)]
    [InlineData("completed")]
    public void Select_RejectsStatusesOtherThanWorkFinished(string status)
    {
        _booking.Status = status;

        Assert.Throws<InvalidOperationException>(() =>
            PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash));

        Assert.Equal(status, _booking.Status);
        Assert.Null(_booking.SelectedPaymentMethod);
    }

    [Fact]
    public void Select_RejectsUnauthorizedActorsAndPreservesPriorSelection()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);

        BookingActor[] unauthorizedActors =
        [
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(_booking.ProviderId, BookingActorRole.Provider),
            new(_booking.CustomerId, BookingActorRole.Provider),
            new(Guid.Empty, BookingActorRole.Customer)
        ];

        Assert.All(unauthorizedActors, actor =>
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                PaymentMethodSelection.Select(_booking, actor, PaymentMethod.OnlineDemo));
            AssertPriorSelection();
        });
    }

    [Fact]
    public void Select_RejectsMissingAndUnsupportedMethodsAndPreservesPriorSelection()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);

        Assert.Throws<ArgumentOutOfRangeException>("method", () =>
            PaymentMethodSelection.Select(_booking, Customer, null));
        AssertPriorSelection();

        Assert.Throws<ArgumentOutOfRangeException>("method", () =>
            PaymentMethodSelection.Select(_booking, Customer, (PaymentMethod)99));
        AssertPriorSelection();
    }

    private void AssertPriorSelection()
    {
        Assert.Equal(PaymentMethod.Cash, _booking.SelectedPaymentMethod);
        Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
    }
}
