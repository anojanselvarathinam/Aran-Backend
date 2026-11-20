using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingCompletionServiceTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        Status = BookingStatus.WorkFinished
    };
    private readonly BookingConfirmationService _confirmations = new(new FixedClock(Now.AddMinutes(-1)));
    private readonly BookingCompletionService _service = new(new FixedClock(Now));

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);
    private BookingActor Provider => new(_booking.ProviderId, BookingActorRole.Provider);

    [Fact]
    public void Complete_CashRequiresAndPreservesBothConfirmations()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        var workConfirmedAt = _confirmations.ConfirmWork(_booking, Customer);
        var cashAcknowledgedAt = _confirmations.AcknowledgeCash(_booking, Provider);

        AssertCompleted(_service.Complete(_booking, Customer));

        Assert.Equal(PaymentMethod.Cash, _booking.SelectedPaymentMethod);
        Assert.Equal(workConfirmedAt, _booking.WorkConfirmedAtUtc);
        Assert.Equal(cashAcknowledgedAt, _booking.CashAcknowledgedAtUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Complete_RejectsCashWhenEitherConfirmationIsMissing(bool confirmWork)
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.Cash);
        if (confirmWork)
            _confirmations.ConfirmWork(_booking, Customer);
        else
            _confirmations.AcknowledgeCash(_booking, Provider);

        AssertRejectedWithoutChanges();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complete_OnlineDemoCompletesJobWithoutPaymentAcknowledgment(bool runSimulation)
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);
        var workConfirmedAt = _confirmations.ConfirmWork(_booking, Customer);
        if (runSimulation)
            Assert.Equal("Simulated", OnlineDemoCheckout.Run(_booking, Customer)?.Status);

        AssertCompleted(_service.Complete(_booking, Customer));

        Assert.Equal(PaymentMethod.OnlineDemo, _booking.SelectedPaymentMethod);
        Assert.Equal(workConfirmedAt, _booking.WorkConfirmedAtUtc);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(99)]
    public void Complete_RejectsMissingOrUnsupportedMethod(int? method)
    {
        _confirmations.ConfirmWork(_booking, Customer);
        _booking.SelectedPaymentMethod = (PaymentMethod?)method;

        AssertRejectedWithoutChanges();
    }

    [Fact]
    public void Complete_RejectsUnauthorizedActorsAndWrongRoles()
    {
        PrepareDemoBooking();
        BookingActor[] denied = [new(Guid.NewGuid(), BookingActorRole.Customer),
            Provider, new(Customer.Id, BookingActorRole.Provider)];

        Assert.All(denied, actor =>
        {
            Assert.Throws<UnauthorizedAccessException>(() => _service.Complete(_booking, actor));
            Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
            Assert.Null(_booking.CompletedAtUtc);
        });

        AssertCompleted(_service.Complete(_booking, Customer));
        Assert.Throws<UnauthorizedAccessException>(() => _service.Complete(_booking, Provider));
        AssertCompleted(_booking.CompletedAtUtc!.Value);
    }

    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.OnTheWay)]
    [InlineData(BookingStatus.Completed)]
    public void Complete_RejectsIncorrectStatusOrCompletedWithoutTimestamp(string status)
    {
        PrepareDemoBooking();
        _booking.Status = status;

        AssertRejectedWithoutChanges();
    }

    [Fact]
    public void Complete_RepeatPreservesOriginalUtcTimestamp()
    {
        PrepareDemoBooking();
        AssertCompleted(_service.Complete(_booking, Customer));
        var retry = new BookingCompletionService(new FixedClock(Now.AddMinutes(5)));

        AssertCompleted(retry.Complete(_booking, Customer));
    }

    [Fact]
    public void Advance_ProviderCannotBypassCompletionChecks()
    {
        PrepareDemoBooking();

        Assert.Throws<InvalidOperationException>(() =>
            BookingProgressService.Advance(_booking, Provider, BookingStatus.Completed));

        Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
        Assert.Null(_booking.CompletedAtUtc);
    }

    private void PrepareDemoBooking()
    {
        PaymentMethodSelection.Select(_booking, Customer, PaymentMethod.OnlineDemo);
        _confirmations.ConfirmWork(_booking, Customer);
    }

    private void AssertCompleted(DateTimeOffset timestamp)
    {
        Assert.True(Now.EqualsExact(timestamp));
        Assert.Equal(timestamp, _booking.CompletedAtUtc);
        Assert.Equal(BookingStatus.Completed, _booking.Status);
        Assert.Equal("Completed", BookingProgressService.Read(_booking, Customer).Status);
    }

    private void AssertRejectedWithoutChanges()
    {
        var before = (_booking.Status, _booking.CompletedAtUtc, _booking.SelectedPaymentMethod,
            _booking.WorkConfirmedAtUtc, _booking.CashAcknowledgedAtUtc);

        Assert.Throws<InvalidOperationException>(() => _service.Complete(_booking, Customer));

        Assert.Equal(before, (_booking.Status, _booking.CompletedAtUtc, _booking.SelectedPaymentMethod,
            _booking.WorkConfirmedAtUtc, _booking.CashAcknowledgedAtUtc));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
