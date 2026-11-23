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
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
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

        var existing = await SeedExistingMessageAsync(host, booking);
        using var response = await SendAsync(host, invalidCase is null ? null : CreateToken(invalidCase),
            MessageHistoryPath(booking.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        Assert.Empty(lookup.Calls);
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    [Fact]
    public async Task BookingMessageHistory_ConcealsMissingBookingsAndDeniesUnmappedOrUnauthorizedActors()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var token = CreateToken(role: "Provider");
        await using var customerHost = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageHistory: true);

        var customerMessage = await SeedExistingMessageAsync(customerHost, booking);
        using var missing = await SendAsync(customerHost, token, MessageHistoryPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Empty(missingBody);
        Assert.Equal("no-store", Assert.Single(missing.Headers.GetValues("Cache-Control")));
        Assert.False(missing.Headers.Contains("Link"));

        await AssertChatStateUnchangedAsync(customerHost, booking, customerMessage);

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
            var existing = await SeedExistingMessageAsync(host, booking);
            using var response = await SendAsync(host, token, MessageHistoryPath(booking.Id) + "?limit=2&cursor=invalid", conflictingHeaders: true);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
            Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
            Assert.False(response.Headers.Contains("Link"));
            await AssertChatStateUnchangedAsync(host, booking, existing);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingMessageHistory_PaginatesWithoutChangingTheArrayOrSkippingRows(bool forProvider)
    {
        var booking = CreateBooking();
        var otherBooking = CreateBooking();
        otherBooking.CustomerId = booking.CustomerId;
        otherBooking.ProviderId = booking.ProviderId;
        var customer = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var provider = new BookingActor(booking.ProviderId, BookingActorRole.Provider);
        var lookup = new HistoryParticipantLookup(forProvider ? provider : customer);
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingMessageHistory: true);
        var time = DateTimeOffset.UnixEpoch;
        var first = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000001"),
            booking.Id, booking.CustomerId, "First", time);
        var second = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000002"),
            booking.Id, booking.ProviderId, "Second", time);
        var third = new BookingChatMessage(Guid.Parse("00000000-0000-0000-0000-000000000003"),
            booking.Id, booking.CustomerId, "Third", time.ToOffset(TimeSpan.FromHours(5.5)));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.AddRange(otherBooking, third, first, second);
            await db.SaveChangesAsync();
        }

        var token = CreateToken();
        var path = MessageHistoryPath(booking.Id);
        using var page = await SendAsync(host, token, path + "?limit=2");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("no-store", Assert.Single(page.Headers.GetValues("Cache-Control")));
        using var pageJson = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
        Assert.Collection(pageJson.RootElement.EnumerateArray(),
            item => AssertHistoryItem(item, first, "customer"),
            item => AssertHistoryItem(item, second, "provider"));
        var link = Assert.Single(page.Headers.GetValues("Link"));
        Assert.StartsWith("<" + path + "?limit=2&cursor=", link);
        Assert.EndsWith(">; rel=" + (char)34 + "next" + (char)34, link);
        var next = link[1..link.IndexOf('>')];
        using var last = await SendAsync(host, token, next);
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.Equal("no-store", Assert.Single(last.Headers.GetValues("Cache-Control")));
        using var lastJson = JsonDocument.Parse(await last.Content.ReadAsStringAsync());
        AssertHistoryItem(Assert.Single(lastJson.RootElement.EnumerateArray()), third, "customer");
        Assert.False(last.Headers.Contains("Link"));

        using var exact = await SendAsync(host, token, path + "?limit=3");
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
        Assert.False(exact.Headers.Contains("Link"));

        using var other = await SendAsync(host, token, MessageHistoryPath(otherBooking.Id) + "?limit=2");
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal("no-store", Assert.Single(other.Headers.GetValues("Cache-Control")));

        using var wrongBooking = await SendAsync(host, token, next.Replace(path, MessageHistoryPath(otherBooking.Id)));
        Assert.Equal(HttpStatusCode.BadRequest, wrongBooking.StatusCode);
        Assert.Empty(await wrongBooking.Content.ReadAsStringAsync());
        Assert.Equal("no-store", Assert.Single(wrongBooking.Headers.GetValues("Cache-Control")));
        Assert.False(wrongBooking.Headers.Contains("Link"));

        var offset = next.IndexOf("cursor=", StringComparison.Ordinal) + "cursor=".Length;
        var tampered = next[..offset] + (next[offset] == 'A' ? 'B' : 'A') + next[(offset + 1)..];
        using var modified = await SendAsync(host, token, tampered);
        await AssertRejectedMessageCursorAsync(modified);

        lookup.Actor = forProvider ? customer : provider;
        using var participantPage = await SendAsync(host, token, path + "?limit=2");
        Assert.Equal(HttpStatusCode.OK, participantPage.StatusCode);
        Assert.True(participantPage.Headers.Contains("Link"));
        using var wrongActor = await SendAsync(host, token, next);
        await AssertRejectedMessageCursorAsync(wrongActor);

        await using var verificationScope = host.Services.CreateAsyncScope();
        var verificationContext = verificationScope.ServiceProvider.GetRequiredService<AranDbContext>();
        var savedMessages = await verificationContext.Set<BookingChatMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(new[] { first, second, third }.OrderBy(message => message.Id),
            savedMessages.OrderBy(message => message.Id));
        await AssertSummaryBookingUnchangedAsync(host, booking);
        await AssertSummaryBookingUnchangedAsync(host, otherBooking);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=1.5")]
    [InlineData("?limit=")]
    [InlineData("?limit=1&limit=2")]
    [InlineData("?cursor=malformed")]
    [InlineData("?limit=2&cursor=")]
    [InlineData("?limit=2&cursor=malformed")]
    [InlineData("?limit=2&cursor=a&cursor=b")]
    [InlineData("?limit=2&cursor=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%21")]
    public async Task BookingMessageHistory_RejectsInvalidPagination(string query)
    {
        var booking = CreateBooking();
        var lookup = new RecordingLookup(new BookingActor(booking.CustomerId, BookingActorRole.Customer));
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingMessageHistory: true);

        var existing = await SeedExistingMessageAsync(host, booking);
        using var response = await SendAsync(host, CreateToken(), MessageHistoryPath(booking.Id) + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    private static async Task AssertRejectedMessageCursorAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
    }

    private sealed class HistoryParticipantLookup(BookingActor actor) : IBookingActorLookup
    {
        public BookingActor Actor { get; set; } = actor;

        public Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
            string issuer, string subject, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BookingActor>>([Actor]);
    }

    private static string MessageHistoryPath(Guid id) => $"/api/nearfix/bookings/{id}/messages";

    private static void AssertHistoryItem(JsonElement item, BookingChatMessage message, string role)
    {
        Assert.Equal(new[] { "createdAtUtc", "messageId", "senderRole", "text" },
            item.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(message.Id, item.GetProperty("messageId").GetGuid());
        Assert.Equal(role, item.GetProperty("senderRole").GetString());
        Assert.Equal(message.Text, item.GetProperty("text").GetString());
        Assert.True(message.CreatedAtUtc.ToUniversalTime().EqualsExact(item.GetProperty("createdAtUtc").GetDateTimeOffset()));
    }
}
