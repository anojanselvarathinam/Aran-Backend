using System.Net;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_SearchesScopedBookingsWithFiltersAndProtectedPagination(bool forProvider)
    {
        var first = CreateBooking();
        first.ServiceName = "Kitchen repair";
        first.CategoryId = Guid.NewGuid();
        first.Status = BookingStatus.WorkFinished;
        first.CreatedAtUtc = DateTimeOffset.UnixEpoch;
        var second = CreateBooking();
        second.CustomerId = first.CustomerId;
        second.ProviderId = first.ProviderId;
        second.ServiceName = "Bathroom repair";
        second.CategoryId = first.CategoryId;
        second.Status = first.Status;
        second.CreatedAtUtc = first.CreatedAtUtc;
        second.RequestedAt = first.RequestedAt.AddMinutes(-1);
        var foreign = CreateBooking();
        foreign.ServiceName = first.ServiceName;
        foreign.CategoryId = first.CategoryId;
        foreign.Status = first.Status;
        foreign.CreatedAtUtc = first.CreatedAtUtc;
        var differentCategory = CreateBooking();
        differentCategory.CustomerId = first.CustomerId;
        differentCategory.ProviderId = first.ProviderId;
        differentCategory.ServiceName = first.ServiceName;
        differentCategory.Status = first.Status;
        differentCategory.CreatedAtUtc = first.CreatedAtUtc;
        var nonmatching = CreateBooking();
        nonmatching.CustomerId = first.CustomerId;
        nonmatching.ProviderId = first.ProviderId;
        nonmatching.ServiceName = "Inspection";
        nonmatching.CategoryId = first.CategoryId;
        nonmatching.Status = first.Status;
        nonmatching.CreatedAtUtc = first.CreatedAtUtc;
        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(first, forProvider), forProvider);
        await SeedHistoryBookingsAsync(host, [first, second, foreign, differentCategory, nonmatching]);
        var token = CreateToken();
        var filters = $"&categoryId={first.CategoryId:D}&status=work_finished&fromUtc=1970-01-01T00:00:00Z&toUtc=1970-01-01T00:00:00Z";

        using var match = await SendAsync(host, token, $"{path}?search=%20{second.Id:D}%20{filters}");
        await AssertHistoryResponseAsync(match, [second]);
        Assert.False(match.Headers.Contains("Link"));
        foreach (var id in new[] { Guid.NewGuid(), foreign.Id, differentCategory.Id })
        {
            using var missed = await SendAsync(host, token, $"{path}?search={id:D}{filters}");
            await AssertHistoryResponseAsync(missed, []);
        }

        using var page = await SendAsync(host, token, path + "?limit=1&search=%20repair%20" + filters);
        await AssertHistoryResponseAsync(page, [first]);
        var next = ReadHistoryNextLink(page);
        Assert.Contains("&search=repair", next);
        using var last = await SendAsync(host, token, next);
        await AssertHistoryResponseAsync(last, [second]);
        Assert.False(last.Headers.Contains("Link"));

        // Both rows still match the shorter keyword, so anchor lookup alone cannot reject it.
        foreach (var changed in new[] { next.Replace("&search=repair", "&search=pair", StringComparison.Ordinal),
            next.Replace("&search=repair", "", StringComparison.Ordinal) })
        {
            using var rejected = await SendAsync(host, token, changed);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Empty(await rejected.Content.ReadAsStringAsync());
            Assert.True(rejected.Headers.CacheControl?.NoStore);
        }

        await using var foreignHost = await CreateHistoryTestHostAsync(HistoryActor(foreign, forProvider), forProvider);
        await SeedHistoryBookingsAsync(foreignHost, [first, second, foreign]);
        using var foreignCursor = await SendAsync(foreignHost, token, next);
        Assert.Equal(HttpStatusCode.BadRequest, foreignCursor.StatusCode);
        Assert.Empty(await foreignCursor.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("%20%20")]
    [InlineData("repair&search=repair")]
    [InlineData("overlong")]
    public async Task BookingHistory_RejectsInvalidSearch(string search)
    {
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(CreateBooking(), false), false);
        using var response = await SendAsync(host, CreateToken(),
            $"{CustomerHistoryPath}?search={(search == "overlong" ? new string('x', 101) : search)}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }
}
