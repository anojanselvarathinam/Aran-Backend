using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingTimeline_ReturnsOnlyPersistedActivityForEitherParticipant(bool forProvider)
    {
        var booking = CreateBooking();
        var empty = CreateBooking();
        var other = CreateBooking();
        empty.CustomerId = booking.CustomerId;
        empty.ProviderId = booking.ProviderId;
        var createdAt = DateTimeOffset.UnixEpoch.AddHours(1);
        booking.CreatedAtUtc = createdAt;
        booking.Status = BookingStatus.Completed;
        var first = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000001"),
            booking.Id, booking.CustomerId, "Private first message", createdAt);
        var second = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000002"),
            booking.Id, booking.ProviderId, "Private second message", createdAt.ToOffset(TimeSpan.FromHours(5.5)));
        var later = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.CustomerId, "Later message", createdAt.AddMinutes(1));
        var earlier = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.CustomerId, "Earlier message", createdAt.AddTicks(-1));
        BookingChatMessage[] messages =
        [
            later, second, first, earlier,
            new(Guid.NewGuid(), other.Id, other.CustomerId, "Other booking", createdAt)
        ];

        var lookup = new HistoryParticipantLookup(HistoryActor(booking, forProvider));
        await using var host = await CreateTestHostAsync(lookup,
            booking, mapBookingMessageHistory: true);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.AddRange(empty, other);
            db.AddRange(messages);
            await db.SaveChangesAsync();
        }

        var token = CreateToken();
        using var response = await SendAsync(host, token, TimelinePath(booking.Id));
        var events = await ReadTimelineAsync(response, booking.Id);
        Assert.Collection(events,
            entry => AssertTimelineEvent(entry, "message_sent", earlier.CreatedAtUtc, earlier.Id),
            entry => AssertTimelineEvent(entry, "booking_created", createdAt),
            entry => AssertTimelineEvent(entry, "message_sent", first.CreatedAtUtc, first.Id),
            entry => AssertTimelineEvent(entry, "message_sent", second.CreatedAtUtc, second.Id),
            entry => AssertTimelineEvent(entry, "message_sent", later.CreatedAtUtc, later.Id));

        using var emptyResponse = await SendAsync(host, token, TimelinePath(empty.Id));
        AssertTimelineEvent(Assert.Single(await ReadTimelineAsync(emptyResponse, empty.Id)),
            "booking_created", empty.CreatedAtUtc);

        var path = TimelinePath(booking.Id);
        var next = path + "?limit=1";
        string? firstLink = null;
        for (var index = 0; index < events.Length; index++)
        {
            using var page = await SendAsync(host, token, next);
            Assert.Equal(events[index].GetRawText(), Assert.Single(await ReadTimelineAsync(page, booking.Id)).GetRawText());
            if (index == events.Length - 1)
            {
                Assert.False(page.Headers.Contains("Link"));
                break;
            }

            next = TimelineNextLink(page, path);
            firstLink ??= next;
        }
        lookup.Actor = HistoryActor(booking, !forProvider);
        using var oppositeParticipant = await SendAsync(host, token, path + "?limit=1");
        Assert.Single(await ReadTimelineAsync(oppositeParticipant, booking.Id));
        using var replay = await SendAsync(host, token, firstLink!);
        await AssertTimelineBadPaginationAsync(replay);
        lookup.Actor = HistoryActor(booking, forProvider);

        using var emptyPage = await SendAsync(host, token, TimelinePath(empty.Id) + "?limit=1");
        AssertTimelineEvent(Assert.Single(await ReadTimelineAsync(emptyPage, empty.Id)),
            "booking_created", empty.CreatedAtUtc);
        Assert.False(emptyPage.Headers.Contains("Link"));

        const string messageFilter = "&eventType=message_sent";
        using var creationOnly = await SendAsync(host, token, path + "?eventType=booking_created&limit=1");
        AssertTimelineEvent(Assert.Single(await ReadTimelineAsync(creationOnly, booking.Id)), "booking_created", createdAt);
        Assert.False(creationOnly.Headers.Contains("Link"));

        using var allMessages = await SendAsync(host, token, path + "?eventType=message_sent");
        var expectedMessages = events.Where(entry => entry.GetProperty("type").GetString() == "message_sent")
            .Select(entry => entry.GetRawText()).ToArray();
        Assert.Equal(expectedMessages, (await ReadTimelineAsync(allMessages, booking.Id)).Select(entry => entry.GetRawText()));

        var filteredNext = path + "?limit=1" + messageFilter;
        for (var index = 0; index < expectedMessages.Length; index++)
        {
            using var page = await SendAsync(host, token, filteredNext);
            Assert.Equal(expectedMessages[index], Assert.Single(await ReadTimelineAsync(page, booking.Id)).GetRawText());
            if (index == expectedMessages.Length - 1)
            {
                Assert.False(page.Headers.Contains("Link"));
                break;
            }

            filteredNext = TimelineNextLink(page, path);
            Assert.EndsWith(messageFilter, filteredNext);
            if (index == 0)
            {
                foreach (var invalidScope in new[]
                {
                    filteredNext.Replace(messageFilter, ""),
                    filteredNext.Replace(messageFilter, "&eventType=booking_created"),
                    firstLink + messageFilter
                })
                {
                    using var rejected = await SendAsync(host, token, invalidScope);
                    await AssertTimelineBadPaginationAsync(rejected);
                }

                lookup.Actor = HistoryActor(booking, !forProvider);
                using var filteredReplay = await SendAsync(host, token, filteredNext);
                await AssertTimelineBadPaginationAsync(filteredReplay);
                lookup.Actor = HistoryActor(booking, forProvider);
            }
        }

        using var emptyMessages = await SendAsync(host, token, TimelinePath(empty.Id) + "?limit=1" + messageFilter);
        Assert.Empty(await ReadTimelineAsync(emptyMessages, empty.Id));
        Assert.False(emptyMessages.Headers.Contains("Link"));

        using var challenge = await SendAsync(host, null, path + "?limit=0");
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        Assert.True(challenge.Headers.CacheControl?.NoStore);

        foreach (var id in new[] { other.Id, Guid.NewGuid() })
        {
            using var hidden = await SendAsync(host, token, TimelinePath(id) + "?eventType=unknown&limit=0");
            await AssertTimelineHiddenAsync(hidden);
        }

        foreach (var original in new[] { booking, empty, other })
            await AssertSummaryBookingUnchangedAsync(host, original);
        await using var verification = host.Services.CreateAsyncScope();
        var reader = verification.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await reader.Set<BookingChatMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(messages.OrderBy(message => message.Id), saved.OrderBy(message => message.Id));
    }

    [Fact]
    public async Task BookingTimeline_ConcealsBookingFromActorMappedToWrongRole()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor),
            booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);

        using var response = await SendAsync(host, CreateToken(role: "Customer"), TimelinePath(booking.Id));
        await AssertTimelineHiddenAsync(response);
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    [Fact]
    public async Task BookingTimeline_RejectsCursorsOutsideTheirScope()
    {
        var booking = CreateBooking();
        booking.ProviderId = booking.CustomerId;
        var other = CreateBooking();
        other.CustomerId = booking.CustomerId;
        var customer = HistoryActor(booking, false);
        var lookup = new HistoryParticipantLookup(customer);
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.Add(other);
            await db.SaveChangesAsync();
        }

        var token = CreateToken();
        var path = TimelinePath(booking.Id);
        using var first = await SendAsync(host, token, path + "?limit=1");
        Assert.Single(await ReadTimelineAsync(first, booking.Id));
        var next = TimelineNextLink(first, path);
        var cursorStart = next.IndexOf("cursor=", StringComparison.Ordinal) + "cursor=".Length;
        var tampered = next[..cursorStart] + (next[cursorStart] == 'A' ? 'B' : 'A') + next[(cursorStart + 1)..];
        var unsigned = WebEncoders.Base64UrlEncode(new byte[24]);
        foreach (var invalid in new[]
        {
            tampered,
            path + "?limit=1&cursor=" + unsigned,
            next.Replace("limit=1", "limit=2"),
            next.Replace(path, TimelinePath(other.Id))
        })
        {
            using var rejected = await SendAsync(host, token, invalid);
            await AssertTimelineBadPaginationAsync(rejected);
        }

        lookup.Actor = HistoryActor(booking, true);
        using var provider = await SendAsync(host, token, path + "?limit=1");
        Assert.Single(await ReadTimelineAsync(provider, booking.Id));
        using var wrongRole = await SendAsync(host, token, next);
        await AssertTimelineBadPaginationAsync(wrongRole);
        await AssertChatStateUnchangedAsync(host, booking, existing);
        await AssertSummaryBookingUnchangedAsync(host, other);
    }

    [Theory]
    [InlineData("?eventType=")]
    [InlineData("?eventType=unknown")]
    [InlineData("?eventType=Message_sent")]
    [InlineData("?eventType=message_sent&eventType=message_sent")]
    [InlineData("?eventType=booking_created&eventType=message_sent")]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=1.5")]
    [InlineData("?limit=")]
    [InlineData("?limit=1&limit=2")]
    [InlineData("?cursor=malformed")]
    [InlineData("?limit=2&cursor=")]
    [InlineData("?limit=2&cursor=%21")]
    [InlineData("?limit=2&cursor=a&cursor=b")]
    public async Task BookingTimeline_RejectsInvalidPagination(string query)
    {
        var booking = CreateBooking();
        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, false)),
            booking, mapBookingMessageHistory: true);
        using var response = await SendAsync(host, CreateToken(), TimelinePath(booking.Id) + query);
        await AssertTimelineBadPaginationAsync(response);
        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    private static string TimelineNextLink(HttpResponseMessage response, string path)
    {
        var link = Assert.Single(response.Headers.GetValues("Link"));
        Assert.StartsWith("<" + path + "?limit=1&cursor=", link);
        Assert.EndsWith(">; rel=\"next\"", link);
        return link[1..link.IndexOf('>')];
    }

    private static async Task AssertTimelineBadPaginationAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.False(response.Headers.Contains("Link"));
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    private static string TimelinePath(Guid id) => $"/api/nearfix/bookings/{id}/timeline";

    private static async Task<JsonElement[]> ReadTimelineAsync(HttpResponseMessage response, Guid bookingId)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "bookingId", "events" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(bookingId, json.RootElement.GetProperty("bookingId").GetGuid());
        return json.RootElement.GetProperty("events").EnumerateArray().Select(entry => entry.Clone()).ToArray();
    }

    private static void AssertTimelineEvent(JsonElement entry, string type, DateTimeOffset occurredAt, Guid? messageId = null)
    {
        string[] fields = messageId.HasValue ? ["messageId", "occurredAtUtc", "type"] : ["occurredAtUtc", "type"];
        Assert.Equal(fields, entry.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(type, entry.GetProperty("type").GetString());
        Assert.True(occurredAt.ToUniversalTime().EqualsExact(entry.GetProperty("occurredAtUtc").GetDateTimeOffset()));
        if (messageId is { } id)
            Assert.Equal(id, entry.GetProperty("messageId").GetGuid());
    }

    private static async Task AssertTimelineHiddenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }
}
