using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Payments;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal sealed class BookingCompletionService(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public DateTimeOffset Complete(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Customer || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer may complete the booking.");

        lock (booking)
        {
            var alreadyCompleted = booking.Status == BookingStatus.Completed && booking.CompletedAtUtc.HasValue;
            if (!alreadyCompleted && booking.Status != BookingStatus.WorkFinished)
                throw new InvalidOperationException("Completion requires Work Finished status.");

            if (booking.SelectedPaymentMethod is not (PaymentMethod.Cash or PaymentMethod.OnlineDemo))
                throw new InvalidOperationException("Completion requires a supported payment method selection.");

            if (booking.WorkConfirmedAtUtc is null)
                throw new InvalidOperationException("Completion requires the customer's work confirmation.");

            if (booking.SelectedPaymentMethod == PaymentMethod.Cash && booking.CashAcknowledgedAtUtc is null)
                throw new InvalidOperationException("Cash completion requires the assigned provider's acknowledgment.");

            if (alreadyCompleted)
                return booking.CompletedAtUtc!.Value;

            var completedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
            booking.CompletedAtUtc = completedAtUtc;
            booking.Status = BookingStatus.Completed;
            return completedAtUtc;
        }
    }
}
