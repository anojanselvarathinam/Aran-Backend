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
    [Fact]
    public async Task BookingChat_KeepsCustomersBookingsSeparateWhenTheyShareAProvider()
    {
        var booking = CreateBooking();
        var otherBooking = CreateBooking();
        otherBooking.ProviderId = booking.ProviderId;
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking,
            mapBookingMessageSend: true, mapBookingMessageHistory: true);

        var createdAt = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var message = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.CustomerId,
            "Customer A's message", createdAt);
        var otherMessage = new BookingChatMessage(Guid.NewGuid(), otherBooking.Id, otherBooking.CustomerId,
            "Customer B's message", createdAt);

        await using (var seedScope = host.Services.CreateAsyncScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<AranDbContext>();
            context.Add(otherBooking);
            context.AddRange(message, otherMessage);
            await context.SaveChangesAsync();
        }

        var token = CreateToken();
        using var history = await SendAsync(host, token, MessageHistoryPath(booking.Id));
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var json = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        AssertHistoryItem(Assert.Single(json.RootElement.EnumerateArray()), message, "customer");

        using var deniedRead = await SendAsync(host, token, MessageHistoryPath(otherBooking.Id));
        using var deniedSend = await PostMessageAsync(host, otherBooking.Id, "Rejected message", token, actor.Id);
        foreach (var response in new[] { deniedRead, deniedSend })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }

        await using var verificationScope = host.Services.CreateAsyncScope();
        var verificationContext = verificationScope.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await verificationContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(item => item.BookingId == booking.Id || item.BookingId == otherBooking.Id)
            .ToListAsync();
        Assert.Equal(new[] { message.Id, otherMessage.Id }.Order(), saved.Select(item => item.Id).Order());
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingMessageHistory_ReturnsOnlyThisBookingsMessagesInStableOrder(bool asProvider)
    {
        var booking = CreateBooking();
        var otherBooking = CreateBooking();
        var actor = asProvider
            ? new BookingActor(booking.ProviderId, BookingActorRole.Provider)
            : new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);

        var tied = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var firstTied = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000001"),
            booking.Id, booking.CustomerId, "First tied", tied);
        var secondTied = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000002"),
            booking.Id, booking.ProviderId, "Second tied", tied);
        var earliest = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.ProviderId, "Earliest", tied.AddMinutes(-1));
        var unrelated = new BookingChatMessage(Guid.NewGuid(), otherBooking.Id, otherBooking.CustomerId,
            "Other booking", tied.AddMinutes(-2));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            dbContext.Add(otherBooking);
            dbContext.AddRange(secondTied, unrelated, firstTied, earliest);
            await dbContext.SaveChangesAsync();
        }

        using var response = await SendAsync(host, CreateToken(), MessageHistoryPath(booking.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Collection(json.RootElement.EnumerateArray(),
            item => AssertHistoryItem(item, earliest, "provider"),
            item => AssertHistoryItem(item, firstTied, "customer"),
            item => AssertHistoryItem(item, secondTied, "provider"));
    }

    [Fact]
    public async Task BookingMessageHistory_ReturnsEmptyArrayForAnAccessibleBookingWithoutMessages()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);

        using var response = await SendAsync(host, CreateToken(), MessageHistoryPath(booking.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task BookingMessageHistory_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreateBooking();
        var lookup = new RecordingLookup(new BookingActor(booking.CustomerId, BookingActorRole.Customer));
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingMessageHistory: true);

        using var response = await SendAsync(host, invalidCase is null ? null : CreateToken(invalidCase),
            MessageHistoryPath(booking.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
    }

    [Fact]
    public async Task BookingMessageHistory_ConcealsMissingBookingsAndDeniesUnmappedOrUnauthorizedActors()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var token = CreateToken(role: "Provider");
        await using var customerHost = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);

        using var missing = await SendAsync(customerHost, token, MessageHistoryPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Empty(missingBody);

        BookingActor?[] denied =
        [
            null,
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.CustomerId, BookingActorRole.Provider),
            new(booking.ProviderId, BookingActorRole.Customer)
        ];

        foreach (var deniedActor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(deniedActor), booking, mapBookingMessageHistory: true);
            using var response = await SendAsync(host, token, MessageHistoryPath(booking.Id), conflictingHeaders: true);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
        }
    }

    private static string MessageHistoryPath(Guid id) => $"/api/nearfix/bookings/{id}/messages";

    private static void AssertHistoryItem(JsonElement item, BookingChatMessage message, string role)
    {
        Assert.Equal(new[] { "createdAtUtc", "messageId", "senderRole", "text" },
            item.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(message.Id, item.GetProperty("messageId").GetGuid());
        Assert.Equal(role, item.GetProperty("senderRole").GetString());
        Assert.Equal(message.Text, item.GetProperty("text").GetString());
        Assert.True(message.CreatedAtUtc.EqualsExact(item.GetProperty("createdAtUtc").GetDateTimeOffset()));
    }
}
