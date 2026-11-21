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
    private const string ProviderHistoryPath = "/api/nearfix/provider/bookings";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_ScopesBothParticipantsAndPagesInSummaryOrderWithoutWriting(bool forProvider)
    {
        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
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
        if (forProvider)
        {
            second.ProviderId = first.ProviderId;
            oldest.ProviderId = first.ProviderId;
            unrelated.CustomerId = first.CustomerId;
        }
        else
        {
            unrelated.ProviderId = first.ProviderId;
        }
        unrelated.RequestedAt = first.RequestedAt.AddDays(1);
        Booking[] bookings = [unrelated, oldest, second, first];

        await using var ownerHost = await CreateHistoryTestHostAsync(HistoryActor(first, forProvider), forProvider);
        await using var otherHost = await CreateHistoryTestHostAsync(HistoryActor(unrelated, forProvider), forProvider);
        await SeedHistoryBookingsAsync(ownerHost, bookings);
        await SeedHistoryBookingsAsync(otherHost, bookings);
        var token = CreateToken();

        var identityQuery = forProvider ? $"providerId={unrelated.ProviderId}" : $"customerId={unrelated.CustomerId}";
        using var full = await SendAsync(ownerHost, token, $"{path}?{identityQuery}");
        await AssertHistoryResponseAsync(full, [first, second, oldest]);
        Assert.False(full.Headers.Contains("Link"));

        using var firstPage = await SendAsync(ownerHost, token, path + "?limit=1");
        await AssertHistoryResponseAsync(firstPage, [first]);
        var nextPath = ReadHistoryNextLink(firstPage);
        using var secondPage = await SendAsync(ownerHost, token, nextPath);
        await AssertHistoryResponseAsync(secondPage, [second]);
        using var finalPage = await SendAsync(ownerHost, token, ReadHistoryNextLink(secondPage));
        await AssertHistoryResponseAsync(finalPage, [oldest]);
        Assert.False(finalPage.Headers.Contains("Link"));

        using var otherHistory = await SendAsync(otherHost, token, path);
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
    [InlineData(false, "missing", HttpStatusCode.Unauthorized)]
    [InlineData(false, "invalid", HttpStatusCode.Unauthorized)]
    [InlineData(false, "wrong-role", HttpStatusCode.Forbidden)]
    [InlineData(false, "unmapped", HttpStatusCode.Forbidden)]
    [InlineData(true, "missing", HttpStatusCode.Unauthorized)]
    [InlineData(true, "invalid", HttpStatusCode.Unauthorized)]
    [InlineData(true, "wrong-role", HttpStatusCode.Forbidden)]
    [InlineData(true, "unmapped", HttpStatusCode.Forbidden)]
    public async Task BookingHistory_RequiresMappedActorInRouteRole(bool forProvider, string scenario, HttpStatusCode expected)
    {
        var requiredRole = forProvider ? BookingActorRole.Provider : BookingActorRole.Customer;
        BookingActor? actor = scenario switch
        {
            "wrong-role" => new(Guid.NewGuid(), forProvider ? BookingActorRole.Customer : BookingActorRole.Provider),
            "unmapped" => null,
            _ => new(Guid.NewGuid(), requiredRole)
        };
        await using var host = await CreateHistoryTestHostAsync(actor, forProvider);
        var token = scenario == "missing" ? null : CreateToken(
            scenario == "invalid" ? "wrong-signature" : null, role: requiredRole.ToString());

        using var response = await SendAsync(host, token, forProvider ? ProviderHistoryPath : CustomerHistoryPath);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_ReturnsEmptyArrayWhenActorHasNoBookings(bool forProvider)
    {
        var booking = CreateBooking();
        var role = forProvider ? BookingActorRole.Provider : BookingActorRole.Customer;
        await using var host = await CreateHistoryTestHostAsync(new BookingActor(Guid.NewGuid(), role), forProvider);
        await SeedHistoryBookingsAsync(host, [booking]);

        using var response = await SendAsync(host, CreateToken(), forProvider ? ProviderHistoryPath : CustomerHistoryPath);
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

    private static string ReadHistoryNextLink(HttpResponseMessage response)
    {
        var link = Assert.Single(response.Headers.GetValues("Link"));
        Assert.StartsWith("</api/nearfix/", link);
        Assert.EndsWith(">; rel=\"next\"", link);
        return link[1..link.IndexOf('>')];
    }

    private Task<WebApplication> CreateHistoryTestHostAsync(BookingActor? actor, bool forProvider) =>
        CreateTestHostAsync(new RecordingLookup(actor), mapBookingHistory: !forProvider,
            mapProviderBookingHistory: forProvider);

    private static BookingActor HistoryActor(Booking booking, bool forProvider) =>
        forProvider ? new(booking.ProviderId, BookingActorRole.Provider) : new(booking.CustomerId, BookingActorRole.Customer);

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
