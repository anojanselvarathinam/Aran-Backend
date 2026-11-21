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
    [Theory]
    [InlineData("Cash")]
    [InlineData("OnlineDemo")]
    public async Task PaymentMethod_SavesSelectionWithoutAdvancingBooking(string method)
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapPaymentMethod: true);

        var token = CreateToken();
        using var response = await PutPaymentMethodAsync(host, booking.Id, method, token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var saved = await ReadBookingAsync(host, booking.Id);
        Assert.Equal(Enum.Parse<PaymentMethod>(method), saved.SelectedPaymentMethod);
        Assert.Equal(BookingStatus.WorkFinished, saved.Status);
        Assert.Equal(booking.WorkConfirmedAtUtc, saved.WorkConfirmedAtUtc);
        Assert.Null(saved.CashAcknowledgedAtUtc);
        Assert.Null(saved.CompletedAtUtc);

        using var repeated = await PutPaymentMethodAsync(host, booking.Id, method, token);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        await AssertPaymentUnchangedAsync(host, saved);
    }

    [Fact]
    public async Task PaymentMethod_RejectsStaleSelectionAndPreservesWinningBookingState()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        Assert.Null(booking.SelectedPaymentMethod);

        var pause = new PauseFirstConfirmation();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            mapPaymentMethod: true, workInterceptor: pause);

        var token = CreateToken();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cashRequest = PutPaymentMethodAsync(host, booking.Id, "Cash", token, deadline.Token);
        try
        {
            await pause.Entered.Task.WaitAsync(deadline.Token);
            using var winner = await PutPaymentMethodAsync(host, booking.Id, "OnlineDemo", token, deadline.Token)
                .WaitAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.NoContent, winner.StatusCode);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }

        using var stale = await cashRequest.WaitAsync(deadline.Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var saved = await ReadBookingAsync(host, booking.Id).WaitAsync(deadline.Token);
        Assert.Equal(PaymentMethod.OnlineDemo, saved.SelectedPaymentMethod);
        booking.SelectedPaymentMethod = PaymentMethod.OnlineDemo;
        await AssertSummaryBookingUnchangedAsync(host, booking).WaitAsync(deadline.Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task PaymentMethod_RejectsMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreatePaymentFixture();
        var lookup = PaymentCustomer(booking);
        await using var host = await CreateTestHostAsync(lookup, booking, mapPaymentMethod: true);
        using var response = await PutPaymentMethodAsync(host, booking.Id, "OnlineDemo",
            invalidCase is null ? null : CreateToken(invalidCase));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
        await AssertPaymentUnchangedAsync(host, booking);
    }

    [Fact]
    public async Task PaymentMethod_ReturnsIdenticalEmptyNotFoundForMissingAndInaccessibleBookings()
    {
        var booking = CreatePaymentFixture();
        var token = CreateToken(role: "Customer");
        await using var customerHost = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapPaymentMethod: true);
        using var missing = await PutPaymentMethodAsync(customerHost, Guid.NewGuid(), "OnlineDemo", token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertPaymentUnchangedAsync(customerHost, booking);

        BookingActor?[] denied =
        [
            null,
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(booking.ProviderId, BookingActorRole.Provider),
            new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.CustomerId, BookingActorRole.Provider)
        ];
        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapPaymentMethod: true);
            using var response = await PutPaymentMethodAsync(host, booking.Id, "OnlineDemo", token);
            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertPaymentUnchangedAsync(host, booking);
        }
    }

    [Theory]
    [InlineData(BookingStatus.WorkFinished, "Card")]
    [InlineData(BookingStatus.WorkFinished, null)]
    [InlineData(BookingStatus.Pending, "OnlineDemo")]
    [InlineData(BookingStatus.ProviderConfirmed, "OnlineDemo")]
    [InlineData(BookingStatus.OnTheWay, "OnlineDemo")]
    [InlineData(BookingStatus.Completed, "OnlineDemo")]
    public async Task PaymentMethod_RejectsInvalidRequestsWithoutChangingSelection(string status, string? method)
    {
        var booking = CreatePaymentFixture();
        booking.Status = status;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapPaymentMethod: true);
        using var response = await PutPaymentMethodAsync(host, booking.Id, method, CreateToken());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPaymentUnchangedAsync(host, booking);
    }

    private static Booking CreatePaymentFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.SelectedPaymentMethod = PaymentMethod.Cash;
        return booking;
    }

    private static RecordingLookup PaymentCustomer(Booking booking) =>
        new(new BookingActor(booking.CustomerId, BookingActorRole.Customer));

    private static async Task AssertPaymentUnchangedAsync(WebApplication host, Booking booking)
    {
        var saved = await ReadBookingAsync(host, booking.Id);
        Assert.Equal(
            (booking.Status, booking.SelectedPaymentMethod, booking.WorkConfirmedAtUtc,
                booking.CashAcknowledgedAtUtc, booking.CompletedAtUtc),
            (saved.Status, saved.SelectedPaymentMethod, saved.WorkConfirmedAtUtc,
                saved.CashAcknowledgedAtUtc, saved.CompletedAtUtc));
    }

    private static async Task<HttpResponseMessage> PutPaymentMethodAsync(
        WebApplication host, Guid bookingId, string? method, string? token, CancellationToken cancellationToken = default)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{bookingId}/payment-method")
        {
            Content = JsonContent.Create(new { method, customerId = Guid.NewGuid() })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, cancellationToken);
    }
}
