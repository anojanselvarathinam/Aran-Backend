using Aran.Api.Modules.NearFix.Bookings.Models;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal enum BookingActorRole
{
    Customer = 1,
    Provider
}

/// <summary>
/// The caller supplies the actor ID and role from trusted backend context.
/// </summary>
internal readonly record struct BookingActor(Guid Id, BookingActorRole Role)
{
    public bool IsParticipant(Booking booking) => Id != Guid.Empty && (Role switch
    {
        BookingActorRole.Customer => Id == booking.CustomerId,
        BookingActorRole.Provider => Id == booking.ProviderId,
        _ => false
    });
}

internal sealed record BookingSummary(Guid BookingId, string ServiceName, DateTimeOffset RequestedAt, string Status);

internal static class BookingProgressService
{
    public static BookingSummary Read(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);

        if (!actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer or assigned provider may read this summary.");

        var statusLabel = booking.Status switch
        {
            BookingStatus.Pending => "Pending provider confirmation",
            BookingStatus.ProviderConfirmed => "Provider Confirmed",
            BookingStatus.OnTheWay => "On the Way",
            BookingStatus.WorkFinished => "Work Finished",
            BookingStatus.Completed => "Completed",
            _ => throw new InvalidOperationException("The booking has an unsupported progress status.")
        };

        var requestedAt = booking.RequestedAtOffsetMinutes is short offset
            ? booking.RequestedAt.ToOffset(TimeSpan.FromMinutes(offset))
            : booking.RequestedAt;
        return new BookingSummary(booking.Id, booking.ServiceName, requestedAt, statusLabel);
    }

    public static void Advance(Booking booking, BookingActor actor, string nextStatus)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Provider || actor.Id == Guid.Empty || actor.Id != booking.ProviderId)
            throw new UnauthorizedAccessException("Only the assigned provider may advance booking progress.");

        lock (booking)
        {
            var canAdvance = (booking.Status, nextStatus) is
                (BookingStatus.Pending, BookingStatus.ProviderConfirmed) or
                (BookingStatus.ProviderConfirmed, BookingStatus.OnTheWay) or
                (BookingStatus.OnTheWay, BookingStatus.WorkFinished);

            if (!canAdvance)
                throw new InvalidOperationException("The requested booking status is not the next progress step.");

            booking.Status = nextStatus;
        }
    }
}
