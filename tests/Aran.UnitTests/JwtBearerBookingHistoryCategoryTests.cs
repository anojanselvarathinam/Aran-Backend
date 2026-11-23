using System.Net;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingHistory_FiltersByPersistedCategoryAndBindsCursorToFilter(bool forProvider)
    {
        var first = CreateBooking();
        first.CategoryId = Guid.NewGuid();
        first.Status = BookingStatus.WorkFinished;
        first.CreatedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        var second = CreateBooking();
        second.CustomerId = first.CustomerId;
        second.ProviderId = first.ProviderId;
        second.CategoryId = first.CategoryId;
        second.Status = first.Status;
        second.CreatedAtUtc = first.CreatedAtUtc;
        second.RequestedAt = first.RequestedAt.AddMinutes(-1);

        var wrongCategory = CreateBooking();
        wrongCategory.CustomerId = first.CustomerId;
        wrongCategory.ProviderId = first.ProviderId;
        wrongCategory.CategoryId = Guid.NewGuid();
        wrongCategory.Status = first.Status;
        wrongCategory.CreatedAtUtc = first.CreatedAtUtc;
        wrongCategory.RequestedAt = first.RequestedAt.AddMinutes(1);
        var wrongStatus = CreateBooking();
        wrongStatus.CustomerId = first.CustomerId;
        wrongStatus.ProviderId = first.ProviderId;
        wrongStatus.CategoryId = first.CategoryId;
        wrongStatus.CreatedAtUtc = first.CreatedAtUtc;
        var outsideRange = CreateBooking();
        outsideRange.CustomerId = first.CustomerId;
        outsideRange.ProviderId = first.ProviderId;
        outsideRange.CategoryId = first.CategoryId;
        outsideRange.Status = first.Status;
        outsideRange.CreatedAtUtc = first.CreatedAtUtc.AddTicks(-1);
        var foreign = CreateBooking();
        foreign.CategoryId = first.CategoryId;
        foreign.Status = first.Status;
        foreign.CreatedAtUtc = first.CreatedAtUtc;
        Booking[] fixtures = [second, wrongCategory, wrongStatus, outsideRange, foreign, first];

        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(first, forProvider), forProvider);
        await SeedDiscoveryCategoryAsync(host, first.CategoryId, active: false);
        await SeedHistoryBookingsAsync(host, fixtures);
        var token = CreateToken();
        const string sharedFilters = "&status=work_finished&fromUtc=1970-01-02T00:00:00Z&toUtc=1970-01-02T00:00:00Z";
        var filter = $"&categoryId={first.CategoryId:D}";

        using var page = await SendAsync(host, token, path + "?limit=1" + sharedFilters + filter.ToUpperInvariant()
            .Replace("CATEGORYID", "categoryId", StringComparison.Ordinal));
        await AssertHistoryResponseAsync(page, [first]);
        var next = ReadHistoryNextLink(page);
        Assert.Contains(filter, next);
        Assert.Contains("&status=work_finished", next);
        Assert.Contains("&fromUtc=", next);
        Assert.Contains("&toUtc=", next);
        using var last = await SendAsync(host, token, next);
        await AssertHistoryResponseAsync(last, [second]);
        Assert.False(last.Headers.Contains("Link"));

        using var unfilteredPage = await SendAsync(host, token, path + "?limit=1" + sharedFilters);
        await AssertHistoryResponseAsync(unfilteredPage, [wrongCategory]);
        var addCategory = ReadHistoryNextLink(unfilteredPage) + $"&categoryId={wrongCategory.CategoryId:D}";
        foreach (var invalid in new[] { next.Replace(filter, "", StringComparison.Ordinal),
            next.Replace(filter, $"&categoryId={wrongCategory.CategoryId:D}", StringComparison.Ordinal), addCategory })
        {
            using var denied = await SendAsync(host, token, invalid);
            await AssertRejectedCategoryHistoryAsync(denied);
        }

        await using var foreignHost = await CreateHistoryTestHostAsync(HistoryActor(foreign, forProvider), forProvider);
        await SeedHistoryBookingsAsync(foreignHost, fixtures);
        using var foreignPage = await SendAsync(foreignHost, token, path + "?limit=1" + sharedFilters + filter);
        await AssertHistoryResponseAsync(foreignPage, [foreign]);
        using var deniedCursor = await SendAsync(foreignHost, token, next);
        await AssertRejectedCategoryHistoryAsync(deniedCursor);

        using var noMatches = await SendAsync(host, token, $"{path}?categoryId={Guid.NewGuid():D}");
        await AssertHistoryResponseAsync(noMatches, []);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "invalid")]
    [InlineData(true, "00000000-0000-0000-0000-000000000000")]
    [InlineData(true, "00000000-0000-0000-0000-000000000001&categoryId=00000000-0000-0000-0000-000000000001")]
    public async Task BookingHistory_RejectsInvalidCategorySelectors(bool forProvider, string category)
    {
        await using var host = await CreateHistoryTestHostAsync(HistoryActor(CreateBooking(), forProvider), forProvider);
        var path = forProvider ? ProviderHistoryPath : CustomerHistoryPath;
        using var response = await SendAsync(host, CreateToken(), $"{path}?categoryId={category}");
        await AssertRejectedCategoryHistoryAsync(response);
    }

    private static async Task AssertRejectedCategoryHistoryAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
    }
}
