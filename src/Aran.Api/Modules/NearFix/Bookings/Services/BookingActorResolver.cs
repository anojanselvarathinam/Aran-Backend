namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal interface IBookingActorLookup
{
    /// <summary>
    /// Returns all authorized mappings for the exact issuer and subject pair from server-side data.
    /// </summary>
    Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
        string issuer, string subject, CancellationToken cancellationToken);
}

internal sealed class BookingActorResolver(IBookingActorLookup lookup)
{
    /// <summary>
    /// Resolves an actor from an already validated identity, or returns null when no single
    /// supported mapping exists. This resolver does not validate tokens and must never receive
    /// identity values supplied directly by a request.
    /// </summary>
    public async Task<BookingActor?> ResolveAsync(
        string? issuer, string? subject, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
            return null;

        var actors = await lookup.FindAuthorizedActorsAsync(issuer, subject, cancellationToken);

        if (actors is not [var actor] || actor.Id == Guid.Empty ||
            actor.Role is not (BookingActorRole.Customer or BookingActorRole.Provider))
            return null;

        return actor;
    }
}
