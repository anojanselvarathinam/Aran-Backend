using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Aran.Api.Modules.NearFix.Payments;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingReviewServiceTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        Status = BookingStatus.Completed,
        CompletedAtUtc = Now.AddMinutes(-1),
        SelectedPaymentMethod = PaymentMethod.OnlineDemo
    };

    private readonly BookingReviewService _service = new(new FixedClock(Now));

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Create_AcceptsBoundaryRatingsAndLinksReviewToBookingParticipants(int rating)
    {
        var review = _service.Create(_booking, Customer, rating, "<example>".PadRight(BookingReviewService.MaxCommentLength), []);

        Assert.NotEqual(Guid.Empty, review.Id);
        Assert.Equal(_booking.Id, review.BookingId);
        Assert.Equal(_booking.CustomerId, review.CustomerId);
        Assert.Equal(_booking.ProviderId, review.ProviderId);
        Assert.Equal(rating, review.Rating);
        Assert.Equal("<example>".PadRight(BookingReviewService.MaxCommentLength), review.Comment);
        Assert.True(Now.EqualsExact(review.CreatedAtUtc));
        Assert.Equal(BookingStatus.Completed, _booking.Status);
        Assert.Equal(PaymentMethod.OnlineDemo, _booking.SelectedPaymentMethod);
        Assert.Null(_booking.CashAcknowledgedAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Create_RejectsOutOfRangeRatings(int rating)
    {
        Assert.Throws<ArgumentOutOfRangeException>("rating", () => _service.Create(_booking, Customer, rating, null, []));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\n")]
    public void Create_TreatsOmittedAndBlankCommentsAsAbsent(string? comment)
    {
        Assert.Null(_service.Create(_booking, Customer, 3, comment, []).Comment);
    }

    [Fact]
    public void Create_RejectsOversizedComment()
    {
        var comment = new string('x', BookingReviewService.MaxCommentLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>("comment", () => _service.Create(_booking, Customer, 3, comment, []));
    }

    [Fact]
    public void Create_RejectsIncompleteBooking()
    {
        _booking.Status = BookingStatus.WorkFinished;

        Assert.Throws<InvalidOperationException>(() => _service.Create(_booking, Customer, 3, null, []));
        Assert.Equal(BookingStatus.WorkFinished, _booking.Status);
    }

    [Fact]
    public void Create_DeniesUnrelatedCustomersAndActorsInWrongRoles()
    {
        BookingActor[] denied =
        [
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(_booking.ProviderId, BookingActorRole.Provider),
            new(_booking.CustomerId, BookingActorRole.Provider),
            new(_booking.ProviderId, BookingActorRole.Customer)
        ];

        Assert.All(denied, actor => Assert.Throws<UnauthorizedAccessException>(
            () => _service.Create(_booking, actor, 3, null, [])));
    }

    [Fact]
    public void Create_RejectsDuplicateForTheSameBookingButAllowsOtherBookingReviews()
    {
        var review = _service.Create(_booking, Customer, 3, null, []);
        var otherBookingReview = review with { BookingId = Guid.NewGuid() };

        Assert.NotEqual(review.Id, _service.Create(_booking, Customer, 5, null, [otherBookingReview]).Id);
        Assert.Throws<InvalidOperationException>(() => _service.Create(_booking, Customer, 5, null, [review]));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
