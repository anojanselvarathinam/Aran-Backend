using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private static readonly DateTimeOffset ClientMessageTimestamp = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingMessage_PersistsServerDerivedSenderAndReturnsOnlyIdAndCreationTime(bool asProvider)
    {
        var booking = CreateBooking();
        var actor = asProvider
            ? new BookingActor(booking.ProviderId, BookingActorRole.Provider)
            : new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var spoofedSender = asProvider ? booking.CustomerId : booking.ProviderId;
        var text = new string('x', BookingChatService.MaxMessageLength);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageSend: true);

        using var response = await PostMessageAsync(host, booking.Id, text, CreateToken(), spoofedSender);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var receipt = json.RootElement;
        Assert.Equal(new[] { "createdAtUtc", "messageId" },
            receipt.EnumerateObject().Select(property => property.Name).Order());
        var messageId = receipt.GetProperty("messageId").GetGuid();
        var createdAt = receipt.GetProperty("createdAtUtc").GetDateTimeOffset();
        Assert.NotEqual(Guid.Empty, messageId);
        Assert.NotEqual(ClientMessageTimestamp, createdAt);
        Assert.Equal(TimeSpan.Zero, createdAt.Offset);

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await context.Set<BookingChatMessage>().AsNoTracking().SingleAsync();
        Assert.Equal(messageId, saved.Id);
        Assert.Equal(booking.Id, saved.BookingId);
        Assert.Equal(actor.Id, saved.SenderId);
        Assert.NotEqual(spoofedSender, saved.SenderId);
        Assert.Equal(text, saved.Text);
        Assert.True(createdAt.EqualsExact(saved.CreatedAtUtc));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task BookingMessage_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreateBooking();
        var lookup = new RecordingLookup(new BookingActor(booking.CustomerId, BookingActorRole.Customer));
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingMessageSend: true);
        var existing = await SeedExistingMessageAsync(host, booking);
        var token = invalidCase is null ? null : CreateToken(invalidCase);

        using var response = await PostMessageAsync(host, booking.Id, "Hello", token, booking.CustomerId);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
        await AssertRejectedMessageLeftStateUnchangedAsync(host, booking, existing);
    }

    [Fact]
    public async Task BookingMessage_ConcealsMissingBookingsAndDeniesUnauthorizedActors()
    {
        var booking = CreateBooking();
        var customer = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var token = CreateToken(role: "Customer");
        await using var customerHost = await CreateTestHostAsync(new RecordingLookup(customer), booking, mapBookingMessageSend: true);

        var customerMessage = await SeedExistingMessageAsync(customerHost, booking);
        using var missing = await PostMessageAsync(customerHost, Guid.NewGuid(), "Hello", token, customer.Id);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Empty(missingBody);
        await AssertRejectedMessageLeftStateUnchangedAsync(customerHost, booking, customerMessage);

        BookingActor?[] denied =
        [
            null,
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.CustomerId, BookingActorRole.Provider),
            new(booking.ProviderId, BookingActorRole.Customer)
        ];

        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageSend: true);
            var existing = await SeedExistingMessageAsync(host, booking);
            using var response = await PostMessageAsync(host, booking.Id, "Hello", token, customer.Id);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
            await AssertRejectedMessageLeftStateUnchangedAsync(host, booking, existing);
        }
    }

    [Fact]
    public async Task BookingMessage_RejectsInvalidTextWithoutSaving()
    {
        var booking = CreateBooking();
        var actor = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingMessageSend: true);
        var token = CreateToken();
        var existing = await SeedExistingMessageAsync(host, booking);
        string?[] invalidTexts = [null, "", " ", new string('x', BookingChatService.MaxMessageLength + 1)];

        foreach (var text in invalidTexts)
        {
            using var response = await PostMessageAsync(host, booking.Id, text, token, actor.Id);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedMessageLeftStateUnchangedAsync(host, booking, existing);
        }
    }

    private static async Task<HttpResponseMessage> PostMessageAsync(
        WebApplication host, Guid bookingId, string? text, string? token, Guid spoofedSender)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{bookingId}/messages")
        {
            Content = JsonContent.Create(new { text, senderId = spoofedSender, role = "Provider", createdAtUtc = ClientMessageTimestamp })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<BookingChatMessage> SeedExistingMessageAsync(WebApplication host, Booking booking)
    {
        var message = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.CustomerId,
            "Existing chat message", DateTimeOffset.UnixEpoch);
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        context.Add(message);
        await context.SaveChangesAsync();
        return message;
    }

    private static async Task AssertRejectedMessageLeftStateUnchangedAsync(
        WebApplication host, Booking booking, BookingChatMessage existing)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var messages = await context.Set<BookingChatMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(existing, Assert.Single(messages));
        await AssertStatusAndTimestampsUnchangedAsync(host, booking);
    }
}
