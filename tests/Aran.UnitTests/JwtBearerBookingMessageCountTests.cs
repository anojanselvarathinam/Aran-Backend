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
    public async Task BookingMessageCount_ReturnsOnlyTheTotalForEitherParticipant(bool forProvider)
    {
        var booking = CreateBooking();
        var other = CreateBooking();
        var empty = CreateBooking();
        empty.CustomerId = booking.CustomerId;
        empty.ProviderId = booking.ProviderId;
        var time = DateTimeOffset.UnixEpoch.AddHours(1);
        BookingChatMessage[] messages =
        [
            new(Guid.NewGuid(), booking.Id, booking.ProviderId, "Provider message", time),
            new(Guid.NewGuid(), booking.Id, booking.CustomerId, "Customer message", time),
            new(Guid.NewGuid(), other.Id, other.CustomerId, "Different booking", time)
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
        var path = MessageHistoryPath(booking.Id) + "/count";
        using var response = await SendAsync(host, token, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        await AssertMessageCountAsync(response, 2);

        using var noMessages = await SendAsync(host, token, MessageHistoryPath(empty.Id) + "/count");
        Assert.Equal(HttpStatusCode.OK, noMessages.StatusCode);
        Assert.True(noMessages.Headers.CacheControl?.NoStore);
        await AssertMessageCountAsync(noMessages, 0);

        using var challenge = await SendAsync(host, null, path);
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        Assert.True(challenge.Headers.CacheControl?.NoStore);

        foreach (var bookingId in new[] { other.Id, Guid.NewGuid() })
        {
            using var hidden = await SendAsync(host, token, MessageHistoryPath(bookingId) + "/count");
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
    public async Task BookingMessageCount_ConcealsBookingFromActorMappedToWrongRole()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);

        using var response = await SendAsync(host, CreateToken(role: "Customer"), MessageHistoryPath(booking.Id) + "/count");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    private static async Task AssertMessageCountAsync(HttpResponseMessage response, int expected)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var field = Assert.Single(json.RootElement.EnumerateObject());
        Assert.Equal("count", field.Name);
        Assert.Equal(expected, field.Value.GetInt32());
    }
}
