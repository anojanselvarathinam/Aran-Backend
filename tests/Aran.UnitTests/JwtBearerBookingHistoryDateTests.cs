using System.Net;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_FiltersCreationInstantsInclusivelyAndBindsCursorToFilters(bool forProvider)
    {
        var first = CreateBooking();
        // Both roles can see these rows, so role isolation cannot rely on the anchor lookup.
        first.ProviderId = first.CustomerId;
        first.Status = BookingStatus.WorkFinished;
        first.CreatedAtUtc = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var second = CreateBooking();
        second.CustomerId = first.CustomerId;
        second.ProviderId = first.ProviderId;
        second.Status = first.Status;
        second.RequestedAt = first.RequestedAt.AddMinutes(-1);
        second.CreatedAtUtc = first.CreatedAtUtc.AddHours(-1).ToOffset(TimeSpan.FromHours(5.5));
        Booking[] excluded = [CreateBooking(), CreateBooking(), CreateBooking()];
        foreach (var booking in excluded)
        {
            booking.CustomerId = first.CustomerId;
            booking.ProviderId = first.ProviderId;
            booking.Status = first.Status;
        }
        excluded[0].CreatedAtUtc = second.CreatedAtUtc.AddTicks(-1);
        excluded[1].CreatedAtUtc = first.CreatedAtUtc.AddTicks(1);
        excluded[2].CreatedAtUtc = first.CreatedAtUtc;
        excluded[2].Status = BookingStatus.Pending;

        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(first, forProvider), forProvider);
        await SeedHistoryBookingsAsync(host, [second, .. excluded, first]);
        var token = CreateToken();
        using var page = await SendAsync(host, token, path +
            "?limit=1&status=work_finished&fromUtc=2030-01-02T14:30:00%2B05:30&toUtc=2030-01-02T05:00:00-05:00");
        await AssertHistoryResponseAsync(page, [first]);
        var next = ReadHistoryNextLink(page);
        Assert.Contains("status=work_finished", next);
        Assert.Contains("fromUtc=2030-01-02T09%3A00%3A00.0000000Z", next);
        Assert.Contains("toUtc=2030-01-02T10%3A00%3A00.0000000Z", next);

        using var last = await SendAsync(host, token, next);
        await AssertHistoryResponseAsync(last, [second]);
        Assert.False(last.Headers.Contains("Link"));

        foreach (var changed in new[] { next.Replace("&status=work_finished", ""), next.Replace("fromUtc=2030-01-02T09", "fromUtc=2030-01-02T08"),
            next.Replace("toUtc=2030-01-02T10", "toUtc=2030-01-02T11") })
        {
            using var rejected = await SendAsync(host, token, changed);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Empty(await rejected.Content.ReadAsStringAsync());
            Assert.True(rejected.Headers.CacheControl?.NoStore);
        }

        var oppositePath = forProvider ? CustomerHistoryPath : ProviderHistoryPath;
        await using var oppositeHost = await CreateHistoryTestHostAsync(HistoryActor(first, !forProvider), !forProvider);
        await SeedHistoryBookingsAsync(oppositeHost, [first, second]);
        using var oppositeFirstPage = await SendAsync(oppositeHost, token, oppositePath + "?limit=1&status=work_finished");
        await AssertHistoryResponseAsync(oppositeFirstPage, [first]);
        using var wrongRoleCursor = await SendAsync(oppositeHost, token, oppositePath + next[path.Length..]);
        Assert.Equal(HttpStatusCode.BadRequest, wrongRoleCursor.StatusCode);
        Assert.Empty(await wrongRoleCursor.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("?fromUtc=")]
    [InlineData("?toUtc=2030-01-02T10:00:00")]
    [InlineData("?fromUtc=2030-02-30T10:00:00Z")]
    [InlineData("?fromUtc=2030-01-02T10:00:00%2B14:01")]
    [InlineData("?fromUtc=2030-01-02T10:00:00Z&fromUtc=2030-01-02T10:00:00Z")]
    [InlineData("?toUtc=2030-01-02T10:00:00Z&toUtc=2030-01-02T10:00:00Z")]
    [InlineData("?fromUtc=2030-01-02T11:00:00Z&toUtc=2030-01-02T10:00:00Z")]
    public async Task BookingHistory_RejectsInvalidDateRanges(string query)
    {
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(CreateBooking(), false), false);
        using var response = await SendAsync(host, CreateToken(), CustomerHistoryPath + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }
}
