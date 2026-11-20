using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;

namespace Aran.Api.Modules.NearFix.Feedback;

internal sealed record BookingReview(
    Guid Id, Guid BookingId, Guid CustomerId, Guid ProviderId, int Rating, string? Comment, DateTimeOffset CreatedAtUtc);

internal sealed class BookingReviewService(TimeProvider? timeProvider = null)
{
    /// <summary>The maximum length of a nonblank comment in UTF-16 code units.</summary>
    public const int MaxCommentLength = 2_000;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// Creates an unsaved review using trusted backend actor and review data.
    /// Durable duplicate prevention requires a database uniqueness constraint on the booking ID.
    /// </summary>
    public BookingReview Create(
        Booking booking, BookingActor actor, int rating, string? comment, IEnumerable<BookingReview> existingReviews)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (actor.Role != BookingActorRole.Customer || !actor.IsParticipant(booking))
            throw new UnauthorizedAccessException("Only the booking customer may submit a review.");

        if (booking.Status != BookingStatus.Completed)
            throw new InvalidOperationException("A review requires a completed booking.");

        if (rating is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(rating), "Rating must be a whole number from 1 to 5.");

        if (string.IsNullOrWhiteSpace(comment))
            comment = null;
        else if (comment.Length > MaxCommentLength)
            throw new ArgumentOutOfRangeException(nameof(comment), $"Comments must be at most {MaxCommentLength} UTF-16 code units.");

        ArgumentNullException.ThrowIfNull(existingReviews);
        if (existingReviews.Any(review => review.BookingId == booking.Id))
            throw new InvalidOperationException("This booking already has a review.");

        return new BookingReview(Guid.NewGuid(), booking.Id, actor.Id, booking.ProviderId,
            rating, comment, _timeProvider.GetUtcNow().ToUniversalTime());
    }
}
