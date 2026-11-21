using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Fact]
    public async Task CashAcknowledgment_OverlappingAndRepeatedRequestsPreserveFirstSavedTimestamp()
    {
        var booking = NewCashFixture();
        var pause = new PauseFirstConfirmation();
        await using var host = await CreateTestHostAsync(new RecordingLookup(new BookingActor(booking.ProviderId, BookingActorRole.Provider)), booking,
            mapCashAcknowledgment: true, workInterceptor: pause);
        var token = CreateToken();
        var first = PutCashAcknowledgmentAsync(host, booking.Id, token);
        DateTimeOffset? winner;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var second = await PutCashAcknowledgmentAsync(host, booking.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
            winner = (await ReadBookingAsync(host, booking.Id)).CashAcknowledgedAtUtc;
            Assert.NotNull(winner);
            Assert.Equal(TimeSpan.Zero, winner.Value.Offset);
            Assert.NotEqual(DateTimeOffset.UnixEpoch, winner.Value);
        }
        finally
        {
            pause.Resume.TrySetResult();
            using var response = await first;
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        await AssertCashStateAsync(host, booking, winner);
        using var repeat = await PutCashAcknowledgmentAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        await AssertCashStateAsync(host, booking, winner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task CashAcknowledgment_ChallengesMissingOrInvalidCredentials(string? invalid)
    {
        var booking = NewCashFixture();
        await using var host = await CreateTestHostAsync(new RecordingLookup(new BookingActor(booking.ProviderId, BookingActorRole.Provider)), booking, mapCashAcknowledgment: true);
        using var response = await PutCashAcknowledgmentAsync(host, booking.Id, invalid is null ? null : CreateToken(invalid));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        await AssertCashStateAsync(host, booking, null);
    }

    [Fact]
    public async Task CashAcknowledgment_ConcealsMissingAndInaccessibleBookings()
    {
        var booking = NewCashFixture();
        var token = CreateToken();
        await using var owner = await CreateTestHostAsync(new RecordingLookup(new BookingActor(booking.ProviderId, BookingActorRole.Provider)), booking, mapCashAcknowledgment: true);
        using var missing = await PutCashAcknowledgmentAsync(owner, Guid.NewGuid(), token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertCashStateAsync(owner, booking, null);

        BookingActor?[] denied = [null, new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.ProviderId, BookingActorRole.Customer), new(booking.CustomerId, BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Customer)];
        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapCashAcknowledgment: true);
            using var response = await PutCashAcknowledgmentAsync(host, booking.Id, token);
            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertCashStateAsync(host, booking, null);
        }
    }

    [Theory]
    [InlineData(BookingStatus.Pending, true)]
    [InlineData(BookingStatus.ProviderConfirmed, true)]
    [InlineData(BookingStatus.OnTheWay, true)]
    [InlineData(BookingStatus.Completed, true)]
    [InlineData(BookingStatus.WorkFinished, false)]
    [InlineData(BookingStatus.WorkFinished, null)]
    public async Task CashAcknowledgment_RejectsWrongStageOrNonCashWithoutWriting(string status, bool? cash)
    {
        var booking = NewCashFixture();
        booking.Status = status;
        booking.SelectedPaymentMethod = cash switch
        {
            true => PaymentMethod.Cash,
            false => PaymentMethod.OnlineDemo,
            null => null
        };
        await using var host = await CreateTestHostAsync(new RecordingLookup(new BookingActor(booking.ProviderId, BookingActorRole.Provider)), booking, mapCashAcknowledgment: true);
        using var response = await PutCashAcknowledgmentAsync(host, booking.Id, CreateToken());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertCashStateAsync(host, booking, null);
    }

    private static Booking NewCashFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.SelectedPaymentMethod = PaymentMethod.Cash;
        booking.WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        return booking;
    }

    private static async Task AssertCashStateAsync(WebApplication host, Booking expected, DateTimeOffset? confirmedAt)
    {
        var saved = await ReadBookingAsync(host, expected.Id);
        Assert.Equal(confirmedAt, saved.CashAcknowledgedAtUtc);
        Assert.Equal((expected.Status, expected.SelectedPaymentMethod, expected.WorkConfirmedAtUtc, expected.CompletedAtUtc),
            (saved.Status, saved.SelectedPaymentMethod, saved.WorkConfirmedAtUtc, saved.CompletedAtUtc));
        Assert.Equal((expected.CustomerId, expected.ProviderId, expected.CategoryId, expected.ServiceName,
            expected.ServiceAreaKey, expected.RequestedAt, expected.CreatedAtUtc),
            (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName,
            saved.ServiceAreaKey, saved.RequestedAt, saved.CreatedAtUtc));
    }

    private static async Task<HttpResponseMessage> PutCashAcknowledgmentAsync(WebApplication host, Guid id, string? token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id}/cash-acknowledgment")
        {
            Content = JsonContent.Create(new { cashAcknowledgedAtUtc = DateTimeOffset.UnixEpoch })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
