using System.Net;
using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_FiltersWithinActorScopeAndPreservesFilterInNextLink(bool forProvider)
    {
        var first = CreateBooking();
        first.Status = BookingStatus.WorkFinished;
        var second = CreateBooking();
        second.CustomerId = first.CustomerId;
        second.ProviderId = first.ProviderId;
        second.Status = BookingStatus.WorkFinished;
        second.RequestedAt = first.RequestedAt.AddDays(-1);
        var differentStatus = CreateBooking();
        differentStatus.CustomerId = first.CustomerId;
        differentStatus.ProviderId = first.ProviderId;
        var foreign = CreateBooking();
        foreign.Status = BookingStatus.WorkFinished;
        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(first, forProvider), forProvider);
        await SeedHistoryBookingsAsync(host, [differentStatus, foreign, second, first]);
        var token = CreateToken();

        using var page = await SendAsync(host, token, path + "?limit=1&status=work_finished");
        await AssertHistoryResponseAsync(page, [first]);
        var next = $"{path}?limit=1&cursor={first.Id:D}&status=work_finished";
        Assert.Equal($"<{next}>; rel=\"next\"", Assert.Single(page.Headers.GetValues("Link")));

        using var last = await SendAsync(host, token, next);
        await AssertHistoryResponseAsync(last, [second]);
        Assert.False(last.Headers.Contains("Link"));

        foreach (var cursor in new[] { foreign.Id, differentStatus.Id })
        {
            using var rejected = await SendAsync(host, token, $"{path}?cursor={cursor:D}&status=work_finished");
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.True(rejected.Headers.CacheControl?.NoStore);
            Assert.Empty(await rejected.Content.ReadAsStringAsync());
            Assert.False(rejected.Headers.Contains("Link"));
        }
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "cancelled")]
    [InlineData(true, "Pending")]
    [InlineData(true, "pending&status=completed")]
    public async Task BookingHistory_RejectsUnsupportedOrAmbiguousStatus(bool forProvider, string status)
    {
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(CreateBooking(), forProvider), forProvider);
        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        using var response = await SendAsync(host, CreateToken(), $"{path}?status={status}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingDashboard_CountsOnlyBookingsInTheMappedActorsScope(bool forProvider)
    {
        var owned = CreateBooking();
        var actor = HistoryActor(owned, forProvider);
        string[] statuses = [BookingStatus.Pending, BookingStatus.ProviderConfirmed, BookingStatus.OnTheWay,
            BookingStatus.WorkFinished, BookingStatus.Completed, BookingStatus.Completed];
        var bookings = statuses.Select(status =>
        {
            var booking = CreateBooking();
            booking.Status = status;
            if (forProvider)
                booking.ProviderId = actor.Id;
            else
                booking.CustomerId = actor.Id;
            return booking;
        }).ToArray();
        var foreign = CreateBooking();
        var foreignId = forProvider ? foreign.ProviderId : foreign.CustomerId;
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), mapBookingDashboards: true);
        await SeedHistoryBookingsAsync(host, [.. bookings, foreign]);

        using var response = await SendAsync(host, CreateToken(), DashboardPath(forProvider) +
            $"?customerId={foreignId}&providerId={foreignId}");
        await AssertDashboardAsync(response, [1, 1, 1, 1, 2]);
        foreach (var booking in bookings.Append(foreign))
            await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingDashboard_ReturnsZeroCountsAndEnforcesJwtAndRole(bool forProvider)
    {
        var role = forProvider ? BookingActorRole.Provider : BookingActorRole.Customer;
        var actor = new BookingActor(Guid.NewGuid(), role);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), mapBookingDashboards: true);
        var path = DashboardPath(forProvider);
        using var empty = await SendAsync(host, CreateToken(), path);
        await AssertDashboardAsync(empty, [0, 0, 0, 0, 0]);

        foreach (var token in new[] { null, CreateToken("wrong-signature") })
        {
            using var challenge = await SendAsync(host, token, path);
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
            Assert.True(challenge.Headers.CacheControl?.NoStore);
            Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        }

        using var wrongRole = await SendAsync(host, CreateToken(), DashboardPath(!forProvider));
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
        Assert.True(wrongRole.Headers.CacheControl?.NoStore);

        await using var unmappedHost = await CreateTestHostAsync(new RecordingLookup(), mapBookingDashboards: true);
        using var unmapped = await SendAsync(unmappedHost, CreateToken(), path);
        Assert.Equal(HttpStatusCode.Forbidden, unmapped.StatusCode);
        Assert.True(unmapped.Headers.CacheControl?.NoStore);
    }

    private static string DashboardPath(bool forProvider) =>
        (forProvider ? ProviderHistoryPath : CustomerHistoryPath) + "/dashboard";

    private static async Task AssertDashboardAsync(HttpResponseMessage response, int[] counts)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var properties = json.RootElement.EnumerateObject().ToArray();
        string[] names = ["pending", "providerConfirmed", "onTheWay", "workFinished", "completed"];
        Assert.Equal(names.Order(StringComparer.Ordinal), properties.Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(counts, names.Select(name => json.RootElement.GetProperty(name).GetInt32()));
    }
}
