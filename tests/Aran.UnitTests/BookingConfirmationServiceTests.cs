using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingConfirmationServiceTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        Status = BookingStatus.WorkFinished
    };

    private readonly BookingConfirmationService _service = new(new FixedClock(Now));

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);
    private BookingActor Provider => new(_booking.ProviderId, BookingActorRole.Provider);

    [Fact]
    public void ConfirmWork_DoesNotAcknowledgeCash()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        AssertNoConfirmations();

        Assert.True(Now.EqualsExact(_service.ConfirmWork(_booking, Customer)));
        Assert.Equal(Now, _booking.WorkConfirmedAtUtc);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
        AssertWorkFinished(PaymentMethod.Cash);
    }

    [Fact]
    public void AcknowledgeCash_DoesNotConfirmWork()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);

        Assert.True(Now.EqualsExact(_service.AcknowledgeCash(_booking, Provider)));
        Assert.Equal(Now, _booking.CashAcknowledgedAtUtc);
        Assert.Null(_booking.WorkConfirmedAtUtc);
        AssertWorkFinished(PaymentMethod.Cash);
    }

    [Fact]
    public void RepeatActions_PreserveTheirSeparateOriginalTimestamps()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        var cashTime = Now.AddMinutes(2);
        var later = new BookingConfirmationService(new FixedClock(cashTime));
        var retry = new BookingConfirmationService(new FixedClock(Now.AddMinutes(5)));

        _service.ConfirmWork(_booking, Customer);
        later.AcknowledgeCash(_booking, Provider);

        Assert.True(Now.EqualsExact(retry.ConfirmWork(_booking, Customer)));
        Assert.True(cashTime.EqualsExact(retry.AcknowledgeCash(_booking, Provider)));
        Assert.Equal(Now, _booking.WorkConfirmedAtUtc);
        Assert.Equal(cashTime, _booking.CashAcknowledgedAtUtc);
        AssertWorkFinished(PaymentMethod.Cash);
    }

    [Fact]
    public void BothActions_RejectUnauthorizedActorsAndWrongRoles()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        BookingActor[] workDenied = [new(Guid.NewGuid(), BookingActorRole.Customer),
            Provider, new(Customer.Id, BookingActorRole.Provider)];
        BookingActor[] cashDenied = [new(Guid.NewGuid(), BookingActorRole.Provider),
            Customer, new(Provider.Id, BookingActorRole.Customer)];

        Assert.All(workDenied, actor => Assert.Throws<UnauthorizedAccessException>(
            () => _service.ConfirmWork(_booking, actor)));
        Assert.All(cashDenied, actor => Assert.Throws<UnauthorizedAccessException>(
            () => _service.AcknowledgeCash(_booking, actor)));
        AssertNoConfirmations();
        AssertWorkFinished(PaymentMethod.Cash);
    }

    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.OnTheWay)]
    [InlineData("completed")]
    public void BothActions_RejectIncorrectBookingStatus(string status)
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        _booking.Status = status;

        Assert.Throws<InvalidOperationException>(() => _service.ConfirmWork(_booking, Customer));
        Assert.Throws<InvalidOperationException>(() => _service.AcknowledgeCash(_booking, Provider));
        AssertNoConfirmations();
        Assert.Equal(status, _booking.Status);
        Assert.Equal(PaymentMethod.Cash, _booking.SelectedPaymentMethod);
    }

    [Fact]
    public void AcknowledgeCash_RejectsMissingMethodAndWorkCanStillBeConfirmed()
    {
        Assert.Throws<InvalidOperationException>(() => _service.AcknowledgeCash(_booking, Provider));
        AssertNoConfirmations();

        _service.ConfirmWork(_booking, Customer);

        Assert.Equal(Now, _booking.WorkConfirmedAtUtc);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
        AssertWorkFinished(null);
    }

    [Fact]
    public void SimulatedCheckout_DoesNotAcknowledgeCashOrCompleteBooking()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);

        Assert.Equal("Simulated", OnlineDemoCheckout.Run(_booking, Customer)?.Status);
        AssertNoConfirmations();
        Assert.Throws<InvalidOperationException>(() => _service.AcknowledgeCash(_booking, Provider));

        _service.ConfirmWork(_booking, Customer);

        Assert.Equal(Now, _booking.WorkConfirmedAtUtc);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
        AssertWorkFinished(PaymentMethod.OnlineDemo);
    }

    private void AssertNoConfirmations()
    {
        Assert.Null(_booking.WorkConfirmedAtUtc);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
    }

    private void AssertWorkFinished(PaymentMethod? expectedMethod)
    {
        Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
        Assert.Equal(expectedMethod, _booking.SelectedPaymentMethod);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
