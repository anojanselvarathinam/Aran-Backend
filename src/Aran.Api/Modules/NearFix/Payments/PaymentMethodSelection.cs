using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;

namespace Aran.Api.Modules.NearFix.Payments;

internal enum PaymentMethod
{
    Cash = 1,
    OnlineDemo
}

internal static class PaymentMethodSelection
{
    /// <summary>Records the booking customer's payment preference in memory.</summary>
    public static void Select(Booking booking, BookingActor actor, PaymentMethod? method)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Customer || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer may select a payment method.");

        if (method is not (PaymentMethod.Cash or PaymentMethod.OnlineDemo))
            throw new ArgumentOutOfRangeException(nameof(method), "Select Cash or OnlineDemo.");

        lock (booking)
        {
            if (booking.Status != BookingStatus.WorkFinished)
                throw new InvalidOperationException("Payment method selection requires Work Finished status.");

            booking.SelectedPaymentMethod = method;
        }
    }
}
