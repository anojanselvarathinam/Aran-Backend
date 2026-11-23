using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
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
        BookingChatMessage[] messages =
        [
            later, second, first,
            new(Guid.NewGuid(), other.Id, other.CustomerId, "Other booking", createdAt)
        ];

        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, forProvider)),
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
            entry => AssertTimelineEvent(entry, "booking_created", createdAt),
            entry => AssertTimelineEvent(entry, "message_sent", first.CreatedAtUtc, first.Id),
            entry => AssertTimelineEvent(entry, "message_sent", second.CreatedAtUtc, second.Id),
            entry => AssertTimelineEvent(entry, "message_sent", later.CreatedAtUtc, later.Id));

        using var emptyResponse = await SendAsync(host, token, TimelinePath(empty.Id));
        AssertTimelineEvent(Assert.Single(await ReadTimelineAsync(emptyResponse, empty.Id)),
            "booking_created", empty.CreatedAtUtc);

        using var challenge = await SendAsync(host, null, TimelinePath(booking.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        Assert.True(challenge.Headers.CacheControl?.NoStore);

        foreach (var id in new[] { other.Id, Guid.NewGuid() })
        {
            using var hidden = await SendAsync(host, token, TimelinePath(id));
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
