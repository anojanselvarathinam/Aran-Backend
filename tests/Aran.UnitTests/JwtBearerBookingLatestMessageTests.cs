using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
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
    public async Task BookingLatestMessage_ReturnsOnlyTheNewestMetadataForEitherParticipant(bool forProvider)
    {
        var booking = CreateBooking();
        var other = CreateBooking();
        var empty = CreateBooking();
        empty.CustomerId = booking.CustomerId;
        empty.ProviderId = booking.ProviderId;
        var time = DateTimeOffset.UnixEpoch.AddHours(1);
        var latest = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000002"),
            booking.Id, booking.ProviderId, "Private message body", time.ToOffset(TimeSpan.FromHours(5.5)));
        BookingChatMessage[] messages =
        [
            latest,
            new(Guid.Parse("00000000-0000-0000-0000-000000000001"), booking.Id, booking.CustomerId, "Tied", time),
            new(Guid.NewGuid(), booking.Id, booking.CustomerId, "Older", time.AddTicks(-1)),
            new(Guid.NewGuid(), other.Id, other.CustomerId, "Different booking", time.AddTicks(1))
        ];

        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, forProvider)),
            booking, mapBookingMessageHistory: true);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.AddRange(other, empty);
            db.AddRange(messages);
            await db.SaveChangesAsync();
        }

        var token = CreateToken();
        var path = MessageHistoryPath(booking.Id) + "/latest";
        using var response = await SendAsync(host, token, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "createdAtUtc", "messageId" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(latest.Id, json.RootElement.GetProperty("messageId").GetGuid());
        Assert.True(latest.CreatedAtUtc.ToUniversalTime().EqualsExact(
            json.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset()));

        using var noMessages = await SendAsync(host, token, MessageHistoryPath(empty.Id) + "/latest");
        Assert.Equal(HttpStatusCode.NoContent, noMessages.StatusCode);
        Assert.True(noMessages.Headers.CacheControl?.NoStore);
        Assert.Empty(await noMessages.Content.ReadAsStringAsync());

        using var challenge = await SendAsync(host, null, path);
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        Assert.True(challenge.Headers.CacheControl?.NoStore);

        foreach (var bookingId in new[] { other.Id, Guid.NewGuid() })
        {
            using var hidden = await SendAsync(host, token, MessageHistoryPath(bookingId) + "/latest");
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.True(hidden.Headers.CacheControl?.NoStore);
            Assert.Empty(await hidden.Content.ReadAsStringAsync());
        }

        await AssertSummaryBookingUnchangedAsync(host, booking);
        await AssertSummaryBookingUnchangedAsync(host, other);
        await AssertSummaryBookingUnchangedAsync(host, empty);
        await using var verification = host.Services.CreateAsyncScope();
        var reader = verification.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await reader.Set<BookingChatMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(messages.OrderBy(message => message.Id), saved.OrderBy(message => message.Id));
    }

    [Fact]
    public async Task BookingLatestMessage_ConcealsBookingFromActorMappedToWrongRole()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);

        using var response = await SendAsync(host, CreateToken(role: "Customer"), MessageHistoryPath(booking.Id) + "/latest");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }
}
