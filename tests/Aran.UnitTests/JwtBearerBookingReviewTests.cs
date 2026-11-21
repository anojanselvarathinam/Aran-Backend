using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Fact]
    public async Task Review_SavesServerDerivedFieldsAndRejectsDuplicatesWithoutOverwriting()
    {
        var booking = CompletedReviewFixture();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapReview: true);
        var token = CreateToken();

        using var created = await PostReviewAsync(host, booking.Id, token, 5, "Good service");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("reviewId", Assert.Single(json.RootElement.EnumerateObject()).Name);
        var id = json.RootElement.GetProperty("reviewId").GetGuid();
        var saved = Assert.Single(await ReadReviewsAsync(host));
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal((id, booking.Id, booking.CustomerId, booking.ProviderId, 5, "Good service"),
            (saved.Id, saved.BookingId, saved.CustomerId, saved.ProviderId, saved.Rating, saved.Comment));
        Assert.Equal(TimeSpan.Zero, saved.CreatedAtUtc.Offset);
        Assert.NotEqual(DateTimeOffset.UnixEpoch, saved.CreatedAtUtc);

        await AssertPaymentUnchangedAsync(host, booking);
        using var duplicate = await PostReviewAsync(host, booking.Id, token, 1, "Different review");
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(saved, Assert.Single(await ReadReviewsAsync(host)));
        await AssertStatusAndTimestampsUnchangedAsync(host, booking);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid-token")]
    [InlineData("low")]
    [InlineData("high")]
    [InlineData("fraction")]
    [InlineData("long-comment")]
    [InlineData("incomplete")]
    public async Task Review_RejectsInvalidRequestsWithoutSaving(string scenario)
    {
        var booking = CompletedReviewFixture();
        if (scenario == "incomplete")
            booking.Status = BookingStatus.WorkFinished;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapReview: true);
        var existing = await SeedUnrelatedReviewAsync(host);
        var token = scenario == "missing" ? null : CreateToken(scenario == "invalid-token" ? "wrong-signature" : null);
        object rating = scenario switch { "low" => 0, "high" => 6, "fraction" => 2.5, _ => 3 };
        var comment = scenario == "long-comment" ? new string('x', BookingReviewService.MaxCommentLength + 1) : null;

        using var response = await PostReviewAsync(host, booking.Id, token, rating, comment);
        Assert.Equal(scenario is "missing" or "invalid-token" ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest,
            response.StatusCode);
        await AssertRejectedReviewPreservedStateAsync(host, booking, existing);
    }

    [Fact]
    public async Task Review_ConcealsMissingAndInaccessibleBookings()
    {
        var booking = CompletedReviewFixture();
        var token = CreateToken();
        await using var owner = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapReview: true);
        var ownerExisting = await SeedUnrelatedReviewAsync(owner);
        using var missing = await PostReviewAsync(owner, Guid.NewGuid(), token, 5);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertRejectedReviewPreservedStateAsync(owner, booking, ownerExisting);

        BookingActor?[] denied = [null, new(Guid.NewGuid(), BookingActorRole.Customer),
            new(booking.ProviderId, BookingActorRole.Provider), new(Guid.NewGuid(), BookingActorRole.Provider), new(booking.CustomerId, BookingActorRole.Provider)];
        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapReview: true);
            var existing = await SeedUnrelatedReviewAsync(host);
            using var response = await PostReviewAsync(host, booking.Id, token, 5);
            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertRejectedReviewPreservedStateAsync(host, booking, existing);
        }
    }

    [Fact]
    public async Task Review_DeniesAnotherCustomersBookingEvenWhenProviderIsShared()
    {
        var booking = CompletedReviewFixture();
        var otherBooking = CompletedReviewFixture();
        otherBooking.ProviderId = booking.ProviderId;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapReview: true);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            context.Bookings.Add(otherBooking);
            await context.SaveChangesAsync();
        }

        var token = CreateToken();
        var existing = await SeedUnrelatedReviewAsync(host);
        using var denied = await PostReviewAsync(host, otherBooking.Id, token, 5, "Good service");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Empty(await denied.Content.ReadAsStringAsync());
        await AssertRejectedReviewPreservedStateAsync(host, otherBooking, existing);

        using var allowed = await PostReviewAsync(host, booking.Id, token, 5, "Good service");
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        var reviews = await ReadReviewsAsync(host);
        Assert.Equal(2, reviews.Length);
        Assert.Contains(existing, reviews);
        Assert.Single(reviews, review => review.BookingId == booking.Id);
    }

    private static Booking CompletedReviewFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.Completed;
        return booking;
    }

    private static async Task<BookingReview> SeedUnrelatedReviewAsync(WebApplication host)
    {
        var booking = CompletedReviewFixture();
        var review = new BookingReview(Guid.NewGuid(), booking.Id, booking.CustomerId, booking.ProviderId,
            4, "Existing review", DateTimeOffset.UnixEpoch);
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        context.AddRange(booking, review);
        await context.SaveChangesAsync();
        return review;
    }

    private static async Task AssertRejectedReviewPreservedStateAsync(
        WebApplication host, Booking booking, BookingReview existing)
    {
        Assert.Equal(existing, Assert.Single(await ReadReviewsAsync(host)));
        await AssertStatusAndTimestampsUnchangedAsync(host, booking);
    }

    private static async Task<BookingReview[]> ReadReviewsAsync(WebApplication host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        return await context.Set<BookingReview>().AsNoTracking().ToArrayAsync();
    }

    private static async Task<HttpResponseMessage> PostReviewAsync(
        WebApplication host, Guid id, string? token, object rating, string? comment = null)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{id}/review")
        {
            Content = JsonContent.Create(new
            {
                rating, comment, bookingId = Guid.NewGuid(), customerId = Guid.NewGuid(),
                providerId = Guid.NewGuid(), createdAtUtc = DateTimeOffset.UnixEpoch
            })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
