using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string CustomerHistoryPath = "/api/nearfix/bookings";

    [Fact]
    public async Task CustomerBookingHistory_ScopesBothCustomersAndPagesInSummaryOrderWithoutWriting()
    {
        var first = CreateBooking();
        first.Id = Guid.Parse("10000000-0000-0000-0000-000000000001");
        first.Status = BookingStatus.WorkFinished;
        first.WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        var second = CreateBooking();
        second.Id = Guid.Parse("10000000-0000-0000-0000-000000000002");
        second.CustomerId = first.CustomerId;
        second.RequestedAt = first.RequestedAt.ToUniversalTime();
        var oldest = CreateBooking();
        oldest.CustomerId = first.CustomerId;
        oldest.RequestedAt = first.RequestedAt.AddDays(-1);
        var unrelated = CreateBooking();
        unrelated.ProviderId = first.ProviderId;
        unrelated.RequestedAt = first.RequestedAt.AddDays(1);
        Booking[] bookings = [unrelated, oldest, second, first];

        await using var ownerHost = await CreateTestHostAsync(PaymentCustomer(first), mapBookingHistory: true);
        await using var otherHost = await CreateTestHostAsync(PaymentCustomer(unrelated), mapBookingHistory: true);
        await SeedHistoryBookingsAsync(ownerHost, bookings);
        await SeedHistoryBookingsAsync(otherHost, bookings);
        var token = CreateToken();

        using var full = await SendAsync(ownerHost, token, CustomerHistoryPath + $"?customerId={unrelated.CustomerId}");
        await AssertHistoryResponseAsync(full, [first, second, oldest]);
        Assert.False(full.Headers.Contains("Link"));

        using var firstPage = await SendAsync(ownerHost, token, CustomerHistoryPath + "?limit=1");
        await AssertHistoryResponseAsync(firstPage, [first]);
        var link = Assert.Single(firstPage.Headers.GetValues("Link"));
        Assert.Equal($"<{CustomerHistoryPath}?limit=1&cursor={first.Id:D}>; rel=\"next\"", link);
        var nextPath = link[1..link.IndexOf('>')];
        using var secondPage = await SendAsync(ownerHost, token, nextPath);
        await AssertHistoryResponseAsync(secondPage, [second]);
        var secondLink = Assert.Single(secondPage.Headers.GetValues("Link"));
        using var finalPage = await SendAsync(ownerHost, token, secondLink[1..secondLink.IndexOf('>')]);
        await AssertHistoryResponseAsync(finalPage, [oldest]);
        Assert.False(finalPage.Headers.Contains("Link"));

        using var otherHistory = await SendAsync(otherHost, token, CustomerHistoryPath);
        await AssertHistoryResponseAsync(otherHistory, [unrelated]);
        using var foreignCursor = await SendAsync(otherHost, token, nextPath);
        Assert.Equal(HttpStatusCode.BadRequest, foreignCursor.StatusCode);
        Assert.True(foreignCursor.Headers.CacheControl?.NoStore);
        Assert.Empty(await foreignCursor.Content.ReadAsStringAsync());
        Assert.False(foreignCursor.Headers.Contains("Link"));

        foreach (var host in new[] { ownerHost, otherHost })
        {
            foreach (var booking in bookings)
                await AssertSummaryBookingUnchangedAsync(host, booking);

            await using var scope = host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            Assert.Equal(bookings.Length, await context.Bookings.CountAsync());
        }
    }

    [Theory]
    [InlineData("missing", HttpStatusCode.Unauthorized)]
    [InlineData("invalid", HttpStatusCode.Unauthorized)]
    [InlineData("provider", HttpStatusCode.Forbidden)]
    [InlineData("unmapped", HttpStatusCode.Forbidden)]
    public async Task CustomerBookingHistory_RequiresMappedCustomer(string scenario, HttpStatusCode expected)
    {
        BookingActor? actor = scenario switch
        {
            "provider" => new(Guid.NewGuid(), BookingActorRole.Provider),
            "unmapped" => null,
            _ => new(Guid.NewGuid(), BookingActorRole.Customer)
        };
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), mapBookingHistory: true);
        var token = scenario == "missing" ? null : CreateToken(scenario == "invalid" ? "wrong-signature" : null, role: "Customer");

        using var response = await SendAsync(host, token, CustomerHistoryPath);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
    }

    [Fact]
    public async Task CustomerBookingHistory_ReturnsEmptyArrayWhenCustomerHasNoBookings()
    {
        var booking = CreateBooking();
        await using var host = await CreateTestHostAsync(new RecordingLookup(
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), booking, mapBookingHistory: true);

        using var response = await SendAsync(host, CreateToken(), CustomerHistoryPath);
        await AssertHistoryResponseAsync(response, []);
        Assert.False(response.Headers.Contains("Link"));
        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=1&limit=2")]
    [InlineData("?cursor=invalid")]
    public async Task CustomerBookingHistory_RejectsInvalidPagination(string query)
    {
        await using var host = await CreateTestHostAsync(PaymentCustomer(CreateBooking()), mapBookingHistory: true);
        using var response = await SendAsync(host, CreateToken(), CustomerHistoryPath + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
    }

    private static async Task AssertHistoryResponseAsync(HttpResponseMessage response, Booking[] expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(expected.Length, items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            var booking = expected[i];
            var item = items[i];
            Assert.Equal(new[] { "bookingId", "requestedAt", "serviceName", "status" },
                item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(booking.Id, item.GetProperty("bookingId").GetGuid());
            Assert.Equal(booking.ServiceName, item.GetProperty("serviceName").GetString());
            Assert.True(booking.RequestedAt.EqualsExact(item.GetProperty("requestedAt").GetDateTimeOffset()));
            Assert.Equal(booking.Status == BookingStatus.WorkFinished ? "Work Finished" : "Pending provider confirmation",
                item.GetProperty("status").GetString());
        }
    }

    private static async Task SeedHistoryBookingsAsync(WebApplication host, Booking[] bookings)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        context.Bookings.AddRange(bookings);
        await context.SaveChangesAsync();
    }
}
