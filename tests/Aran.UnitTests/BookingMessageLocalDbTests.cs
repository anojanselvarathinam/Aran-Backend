using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingMessageLocalDbTests
{
    private const string Audience = "nearfix-booking-message-localdb-test";
    private static readonly DateTimeOffset ServerTime = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);

    [DisposableLocalDbFact("ARAN_RUN_BOOKING_MESSAGE_LOCALDB_HTTP_TEST")]
    public Task Post_StoresOnlyMessagesFromAuthorizedBookingParticipants() => RunAsync(readHistory: false);

    [DisposableLocalDbFact("ARAN_RUN_BOOKING_SEND_TO_HISTORY_LOCALDB_HTTP_TEST")]
    public Task CustomerMessageAppearsInProviderHistoryAndRemainsPrivate() => RunAsync(readHistory: true);

    [DisposableLocalDbFact("ARAN_RUN_BOOKING_CHAT_ISOLATION_LOCALDB_HTTP_TEST")]
    public Task CustomerCannotReadOrSendAcrossBookingsWithTheSameProvider() =>
        RunAsync(readHistory: true, checkCrossBooking: true);

    private static async Task RunAsync(bool readHistory, bool checkCrossBooking = false)
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var booking = new Booking
        {
            CustomerId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            ServiceName = "Synthetic chat fixture"
        };
        var otherBooking = checkCrossBooking
            ? new Booking
            {
                CustomerId = Guid.NewGuid(),
                ProviderId = booking.ProviderId,
                ServiceName = "Synthetic second chat booking"
            }
            : null;
        var signingKey = CreateSigningKey();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            int originalCount;
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                originalCount = await writer.Set<BookingChatMessage>().CountAsync();
                writer.Bookings.Add(booking);
                if (otherBooking is not null)
                    writer.Bookings.Add(otherBooking);
                writer.AddRange(
                    Mapping(issuer, "customer", booking.CustomerId, BookingActorRole.Customer),
                    Mapping(issuer, "provider", booking.ProviderId, BookingActorRole.Provider),
                    Mapping(issuer, "unrelated", Guid.NewGuid(), BookingActorRole.Customer),
                    Mapping(issuer, "wrong-role", booking.CustomerId, BookingActorRole.Provider));
                await writer.SaveChangesAsync();
            }

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [signingKey]);
            builder.Services.AddAuthorization();
            builder.Services.AddScoped(_ =>
            {
                var context = new AranDbContext(options);
                context.Database.UseTransaction(transaction);
                return context;
            });
            builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            builder.Services.AddScoped<BookingChatService>();

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingMessageSend();
            if (readHistory)
                app.MapNearFixBookingMessageHistory();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customerToken = CreateToken(issuer, "customer", signingKey);
            var providerToken = CreateToken(issuer, "provider", signingKey);
            if (otherBooking is not null)
            {
                await AssertCrossBookingIsolationAsync(app, client, customerToken, booking, otherBooking);
                return;
            }

            if (readHistory)
            {
                const string text = "Customer message for the assigned provider.";
                using var sent = await PostAsync(client, booking.Id, customerToken, text, booking.ProviderId);
                var messageId = await ReadReceiptAsync(sent);

                using var history = await GetHistoryAsync(client, booking.Id, providerToken);
                Assert.Equal(HttpStatusCode.OK, history.StatusCode);
                using var json = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
                var message = Assert.Single(json.RootElement.EnumerateArray());
                Assert.Equal(messageId, message.GetProperty("messageId").GetGuid());
                Assert.Equal(text, message.GetProperty("text").GetString());
                Assert.Equal("customer", message.GetProperty("senderRole").GetString());

                var unrelatedToken = CreateToken(issuer, "unrelated", signingKey);
                using var deniedRead = await GetHistoryAsync(client, booking.Id, unrelatedToken);
                using var deniedSend = await PostAsync(client, booking.Id, unrelatedToken, "Unrelated message", booking.CustomerId);
                foreach (var response in new[] { deniedRead, deniedSend })
                {
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                    Assert.Empty(await response.Content.ReadAsStringAsync());
                }

                await using var scope = app.Services.CreateAsyncScope();
                var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
                var saved = await reader.Set<BookingChatMessage>().AsNoTracking().SingleAsync(row => row.BookingId == booking.Id);
                Assert.Equal(new BookingChatMessage(messageId, booking.Id, booking.CustomerId, text, ServerTime), saved);
                Assert.Equal(originalCount + 1, await reader.Set<BookingChatMessage>().CountAsync());
                return;
            }

            var denied = new (Guid BookingId, string? Token, string? Text, HttpStatusCode Status)[]
            {
                (booking.Id, null, "Hello", HttpStatusCode.Unauthorized),
                (booking.Id, CreateToken(issuer, "customer", CreateSigningKey()), "Hello", HttpStatusCode.Unauthorized),
                (Guid.NewGuid(), customerToken, "Hello", HttpStatusCode.NotFound),
                (booking.Id, CreateToken(issuer, "unmapped", signingKey), "Hello", HttpStatusCode.NotFound),
                (booking.Id, CreateToken(issuer, "unrelated", signingKey), "Hello", HttpStatusCode.NotFound),
                (booking.Id, CreateToken(issuer, "wrong-role", signingKey), "Hello", HttpStatusCode.NotFound),
                (booking.Id, customerToken, " ", HttpStatusCode.BadRequest),
                (booking.Id, providerToken, new string('x', BookingChatService.MaxMessageLength + 1), HttpStatusCode.BadRequest)
            };

            foreach (var attempt in denied)
            {
                using var response = await PostAsync(client, attempt.BookingId, attempt.Token, attempt.Text, Guid.NewGuid());
                Assert.Equal(attempt.Status, response.StatusCode);
                if (attempt.Status == HttpStatusCode.NotFound)
                {
                    Assert.Empty(await response.Content.ReadAsStringAsync());
                    Assert.Null(response.Content.Headers.ContentType);
                }
                if (attempt.Status == HttpStatusCode.Unauthorized)
                    Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);

                await using var scope = app.Services.CreateAsyncScope();
                var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
                Assert.Equal(originalCount, await reader.Set<BookingChatMessage>().CountAsync());
            }

            const string customerText = "Customer fixture: can you inspect the leak?";
            const string providerText = "Provider fixture: yes.";
            using var customerResponse = await PostAsync(client, booking.Id, customerToken, customerText, booking.ProviderId);
            using var providerResponse = await PostAsync(client, booking.Id, providerToken, providerText, booking.CustomerId);
            var customerMessageId = await ReadReceiptAsync(customerResponse);
            var providerMessageId = await ReadReceiptAsync(providerResponse);
            Assert.NotEqual(customerMessageId, providerMessageId);

            await using var readScope = app.Services.CreateAsyncScope();
            var context = readScope.ServiceProvider.GetRequiredService<AranDbContext>();
            var messages = await context.Set<BookingChatMessage>().AsNoTracking()
                .Where(message => message.BookingId == booking.Id).ToDictionaryAsync(message => message.Id);
            Assert.Equal(2, messages.Count);
            Assert.Equal(new BookingChatMessage(customerMessageId, booking.Id, booking.CustomerId, customerText, ServerTime),
                messages[customerMessageId]);
            Assert.Equal(new BookingChatMessage(providerMessageId, booking.Id, booking.ProviderId, providerText, ServerTime),
                messages[providerMessageId]);
            Assert.All(messages.Values, message => Assert.True(ServerTime.EqualsExact(message.CreatedAtUtc)));
            Assert.Equal(originalCount + 2, await context.Set<BookingChatMessage>().CountAsync());
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Set<BookingChatMessage>().AnyAsync(row => row.BookingId == booking.Id));
            Assert.False(await reader.Bookings.AnyAsync(row => row.Id == booking.Id));
            if (otherBooking is not null)
            {
                Assert.False(await reader.Set<BookingChatMessage>().AnyAsync(row => row.BookingId == otherBooking.Id));
                Assert.False(await reader.Bookings.AnyAsync(row => row.Id == otherBooking.Id));
            }
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static async Task AssertCrossBookingIsolationAsync(
        WebApplication app, HttpClient client, string token, Booking booking, Booking otherBooking)
    {
        var message = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.CustomerId, "Customer A's message", ServerTime);
        var otherMessage = new BookingChatMessage(Guid.NewGuid(), otherBooking.Id, otherBooking.CustomerId,
            "Customer B's message", ServerTime);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            writer.AddRange(message, otherMessage);
            await writer.SaveChangesAsync();
        }

        using var history = await GetHistoryAsync(client, booking.Id, token);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var json = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        var item = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(message.Id, item.GetProperty("messageId").GetGuid());
        Assert.Equal(message.Text, item.GetProperty("text").GetString());
        Assert.Equal("customer", item.GetProperty("senderRole").GetString());

        using var deniedRead = await GetHistoryAsync(client, otherBooking.Id, token);
        using var deniedSend = await PostAsync(client, otherBooking.Id, token, "Rejected message", otherBooking.CustomerId);
        foreach (var response in new[] { deniedRead, deniedSend })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }

        await using var readScope = app.Services.CreateAsyncScope();
        var reader = readScope.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await reader.Set<BookingChatMessage>().AsNoTracking()
            .Where(row => row.BookingId == booking.Id || row.BookingId == otherBooking.Id)
            .ToListAsync();
        Assert.Equal(message, Assert.Single(saved, row => row.BookingId == booking.Id));
        Assert.Equal(otherMessage, Assert.Single(saved, row => row.BookingId == otherBooking.Id));
    }

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static SymmetricSecurityKey CreateSigningKey() => new(RandomNumberGenerator.GetBytes(32));

    private static string CreateToken(string issuer, string subject, SecurityKey key) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, Guid id, string? token, string? text, Guid clientSenderId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{id}/messages")
        {
            Content = JsonContent.Create(new { text, senderId = clientSenderId, createdAtUtc = DateTimeOffset.UnixEpoch })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetHistoryAsync(HttpClient client, Guid id, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nearfix/bookings/{id}/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<Guid> ReadReceiptAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var receipt = json.RootElement;
        Assert.Equal(new[] { "createdAtUtc", "messageId" },
            receipt.EnumerateObject().Select(property => property.Name).Order());
        Assert.True(ServerTime.EqualsExact(receipt.GetProperty("createdAtUtc").GetDateTimeOffset()));
        var id = receipt.GetProperty("messageId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ServerTime;
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute(string optIn)
        {
            if (Environment.GetEnvironmentVariable(optIn) != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
