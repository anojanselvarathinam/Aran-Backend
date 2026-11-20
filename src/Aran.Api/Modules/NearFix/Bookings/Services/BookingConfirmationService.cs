using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Payments;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal sealed class BookingConfirmationService(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public DateTimeOffset ConfirmWork(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Customer || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer may confirm the work.");

        lock (booking)
        {
            EnsureWorkFinished(booking);
            return booking.WorkConfirmedAtUtc ??= _timeProvider.GetUtcNow().ToUniversalTime();
        }
    }

    public DateTimeOffset AcknowledgeCash(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Provider || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the assigned provider may acknowledge cash receipt.");

        lock (booking)
        {
            EnsureWorkFinished(booking);
            if (booking.SelectedPaymentMethod != PaymentMethod.Cash)
                throw new InvalidOperationException("Cash acknowledgment requires the Cash payment method.");

            return booking.CashAcknowledgedAtUtc ??= _timeProvider.GetUtcNow().ToUniversalTime();
        }
    }

    private static void EnsureWorkFinished(Booking booking)
    {
        if (booking.Status != BookingStatus.WorkFinished)
            throw new InvalidOperationException("Confirmation requires Work Finished status.");
    }
}
