using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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
    public async Task DemoCheckout_ReturnsOnlyBookingIdAndSimulatedStatus()
    {
        var booking = CreateDemoFixture();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapDemoCheckout: true);

        using var response = await PostDemoCheckoutAsync(host, booking.Id, CreateToken());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "bookingId", "status" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(booking.Id, json.RootElement.GetProperty("bookingId").GetGuid());
        Assert.Equal("Simulated", json.RootElement.GetProperty("status").GetString());
        await AssertDemoStateAsync(host, booking);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task DemoCheckout_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreateDemoFixture();
        var lookup = PaymentCustomer(booking);
        await using var host = await CreateTestHostAsync(lookup, booking, mapDemoCheckout: true);
        using var response = await PostDemoCheckoutAsync(host, booking.Id,
            invalidCase is null ? null : CreateToken(invalidCase));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
        await AssertDemoStateAsync(host, booking);
    }

    [Fact]
    public async Task DemoCheckout_ReturnsIdenticalEmptyNotFoundForMissingAndInaccessibleBookings()
    {
        var booking = CreateDemoFixture();
        var token = CreateToken(role: "Customer");
        await using var customerHost = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapDemoCheckout: true);
        using var missing = await PostDemoCheckoutAsync(customerHost, Guid.NewGuid(), token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertDemoStateAsync(customerHost, booking);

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
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapDemoCheckout: true);
            using var response = await PostDemoCheckoutAsync(host, booking.Id, token);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertDemoStateAsync(host, booking);
        }
    }

    [Theory]
    [InlineData(BookingStatus.WorkFinished, "Cash")]
    [InlineData(BookingStatus.WorkFinished, null)]
    [InlineData(BookingStatus.Pending, "OnlineDemo")]
    [InlineData(BookingStatus.ProviderConfirmed, "OnlineDemo")]
    [InlineData(BookingStatus.Completed, "OnlineDemo")]
    [InlineData(BookingStatus.OnTheWay, "OnlineDemo")]
    public async Task DemoCheckout_RejectsIneligibleSavedState(string status, string? method)
    {
        var booking = CreateDemoFixture();
        booking.Status = status;
        booking.SelectedPaymentMethod = method is null ? null : Enum.Parse<PaymentMethod>(method);
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapDemoCheckout: true);

        using var response = await PostDemoCheckoutAsync(host, booking.Id, CreateToken());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        await AssertDemoStateAsync(host, booking);
    }

    private static Booking CreateDemoFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.SelectedPaymentMethod = PaymentMethod.OnlineDemo;
        return booking;
    }

    private static async Task AssertDemoStateAsync(WebApplication host, Booking booking)
    {
        await AssertPaymentUnchangedAsync(host, booking);
        var saved = await ReadBookingAsync(host, booking.Id);
        Assert.Null(saved.CashAcknowledgedAtUtc);
        Assert.Null(saved.CompletedAtUtc);
    }

    private static async Task<HttpResponseMessage> PostDemoCheckoutAsync(
        WebApplication host, Guid id, string? token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{id}/online-demo-checkout")
        {
            Content = JsonContent.Create(new { method = "OnlineDemo", amount = 123 })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
