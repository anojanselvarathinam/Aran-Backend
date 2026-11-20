using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;

namespace Aran.Api.Modules.NearFix.Payments;

internal sealed record DemoCheckoutResult(Guid BookingId)
{
    public string Status => "Simulated";
}

internal static class OnlineDemoCheckout
{
    /// <summary>Runs an amount-free simulation, or returns null when the customer selected Cash.</summary>
    public static DemoCheckoutResult? Run(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Customer || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer may run demo checkout.");

        lock (booking)
        {
            if (booking.Status != BookingStatus.WorkFinished)
                throw new InvalidOperationException("Demo checkout requires Work Finished status.");

            return booking.SelectedPaymentMethod switch
            {
                PaymentMethod.OnlineDemo => new DemoCheckoutResult(booking.Id),
                PaymentMethod.Cash => null,
                _ => throw new InvalidOperationException("Select a supported payment method before checkout.")
            };
        }
    }
}
