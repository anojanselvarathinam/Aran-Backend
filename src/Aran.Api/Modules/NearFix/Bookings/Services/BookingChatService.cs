using Aran.Api.Modules.NearFix.Bookings.Models;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal sealed record BookingChatMessage(Guid Id, Guid BookingId, Guid SenderId, string Text, DateTimeOffset CreatedAtUtc);

internal sealed class BookingChatService(TimeProvider? timeProvider = null)
{
    /// <summary>The maximum length in UTF-16 code units, including whitespace.</summary>
    public const int MaxMessageLength = 2_000;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Creates an unsaved plain-text message using trusted backend identity.</summary>
    public BookingChatMessage Create(Booking booking, BookingActor actor, string? text)
    {
        EnsureParticipant(booking, actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > MaxMessageLength)
            throw new ArgumentOutOfRangeException(nameof(text), $"Messages must be at most {MaxMessageLength} UTF-16 code units.");

        return new BookingChatMessage(Guid.NewGuid(), booking.Id, actor.Id, text, _timeProvider.GetUtcNow().ToUniversalTime());
    }

    /// <summary>Reads the booking's messages from a backend-supplied collection.</summary>
    public static IReadOnlyList<BookingChatMessage> Read(
        Booking booking,
        BookingActor actor,
        IEnumerable<BookingChatMessage> messages)
    {
        EnsureParticipant(booking, actor);
        ArgumentNullException.ThrowIfNull(messages);

        return messages
            .Where(message => message.BookingId == booking.Id)
            .OrderBy(message => message.CreatedAtUtc)
            .ToArray();
    }

    private static void EnsureParticipant(Booking booking, BookingActor actor)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (!actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer or assigned provider may use booking chat.");
    }
}
