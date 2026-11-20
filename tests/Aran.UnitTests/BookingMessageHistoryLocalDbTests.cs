using System.Data.Common;
using System.Data.SqlTypes;
using System.Net;
using System.Net.Http.Headers;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingMessageHistoryLocalDbTests
{
    private const string Audience = "nearfix-booking-history-localdb-test";

    [DisposableLocalDbFact]
    public Task Get_ReturnsOnlyAuthorizedBookingHistoryInSqlServerOrder() => RunAsync(checkPagination: false);

    [DisposableLocalDbFact]
    public Task Get_PaginatesInSqlServerAcrossTiedTimestamps() => RunAsync(checkPagination: true);

    private static async Task RunAsync(bool checkPagination)
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var commands = new MessageQueryRecorder();
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlServer(connection).AddInterceptors(commands).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var booking = CreateBooking(Guid.NewGuid(), Guid.NewGuid());
        var emptyBooking = CreateBooking(booking.CustomerId, booking.ProviderId);
        var otherBooking = CreateBooking(Guid.NewGuid(), Guid.NewGuid());
        Guid[] bookingIds = [booking.Id, emptyBooking.Id, otherBooking.Id];
        var tiedAt = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var customerMessage = new BookingChatMessage(Guid.Parse($"00000001-0000-0000-0000-{suffix}01"),
            booking.Id, booking.CustomerId, "Customer at tied time", tiedAt);
        var providerMessage = new BookingChatMessage(Guid.Parse($"00000000-0000-0000-0000-{suffix}02"),
            booking.Id, booking.ProviderId, "Provider at tied time", tiedAt);
        // The tied IDs deliberately reverse .NET Guid order and SQL Server uniqueidentifier order.
        Assert.True(customerMessage.Id.CompareTo(providerMessage.Id) > 0);
        Assert.True(new SqlGuid(customerMessage.Id).CompareTo(new SqlGuid(providerMessage.Id)) < 0);
        var earliest = new BookingChatMessage(Guid.NewGuid(), booking.Id, booking.ProviderId,
            "Earlier provider message", tiedAt.AddMinutes(-1).ToOffset(TimeSpan.FromHours(5.5)));
        var unrecognizedSender = new BookingChatMessage(Guid.NewGuid(), booking.Id, Guid.NewGuid(),
            "Unrecognized stored sender", tiedAt.AddMinutes(1));
        var unrelated = new BookingChatMessage(Guid.NewGuid(), otherBooking.Id, otherBooking.CustomerId,
            "Other booking message", tiedAt.AddMinutes(-2));

        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.AddRange(booking, emptyBooking, otherBooking);
                writer.AddRange(providerMessage, unrelated, customerMessage, unrecognizedSender, earliest);
                writer.AddRange(
                    Mapping(issuer, "customer", booking.CustomerId, BookingActorRole.Customer),
                    Mapping(issuer, "provider", booking.ProviderId, BookingActorRole.Provider),
                    Mapping(issuer, "unrelated", otherBooking.CustomerId, BookingActorRole.Customer),
                    Mapping(issuer, "wrong-role", booking.CustomerId, BookingActorRole.Provider));
                await writer.SaveChangesAsync();
            }

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [key]);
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

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingMessageHistory();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customerToken = CreateToken(issuer, "customer", key);
            var providerToken = CreateToken(issuer, "provider", key);
            foreach (var token in new[] { customerToken, providerToken })
            {
                using var response = await GetAsync(client, booking.Id, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Collection(json.RootElement.EnumerateArray(),
                    item => AssertMessage(item, earliest, "provider"),
                    item => AssertMessage(item, customerMessage, "customer"),
                    item => AssertMessage(item, providerMessage, "provider"),
                    item => AssertMessage(item, unrecognizedSender, null));

                using var empty = await GetAsync(client, emptyBooking.Id, token);
                Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
                Assert.Equal("[]", await empty.Content.ReadAsStringAsync());
            }

            if (checkPagination)
                await AssertSqlPaginationAsync(client, booking.Id, customerToken, commands);

            var invalidToken = CreateToken(issuer, "customer", new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)));
            foreach (var token in new[] { null, invalidToken })
            {
                using var response = await GetAsync(client, booking.Id, token);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            }

            using var missing = await GetAsync(client, Guid.NewGuid(), customerToken);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var missingBody = await missing.Content.ReadAsStringAsync();
            Assert.Empty(missingBody);
            foreach (var subject in new[] { "unmapped", "unrelated", "wrong-role" })
            {
                using var response = await GetAsync(client, booking.Id, CreateToken(issuer, subject, key));
                Assert.Equal(missing.StatusCode, response.StatusCode);
                Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
                Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
            }
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Set<BookingChatMessage>().AnyAsync(row => bookingIds.Contains(row.BookingId)));
            Assert.False(await reader.Bookings.AnyAsync(row => bookingIds.Contains(row.Id)));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static async Task AssertSqlPaginationAsync(
        HttpClient client, Guid bookingId, string token, MessageQueryRecorder commands)
    {
        var path = $"/api/nearfix/bookings/{bookingId:D}/messages";
        var unpaged = await ReadPageAsync(path);
        Assert.Null(unpaged.Next);
        commands.Queries.Clear();

        var first = await ReadPageAsync(path + "?limit=2");
        Assert.Equal(2, first.Ids.Length);
        Assert.NotNull(first.Next);
        var last = await ReadPageAsync(first.Next);
        Assert.Equal(2, last.Ids.Length);
        Assert.Null(last.Next);
        Assert.Equal(unpaged.Ids, first.Ids.Concat(last.Ids));

        Assert.Equal(2, commands.Queries.Count);
        Assert.All(commands.Queries, query =>
        {
            Assert.Contains("TOP(", query.Sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(3, query.ParameterValues);
        });
        Assert.Contains(" > ", commands.Queries[1].Sql);

        async Task<(Guid[] Ids, string? Next)> ReadPageAsync(string uri)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var ids = json.RootElement.EnumerateArray().Select(item => item.GetProperty("messageId").GetGuid()).ToArray();
            var link = response.Headers.TryGetValues("Link", out var links) ? Assert.Single(links) : null;
            return (ids, link is null ? null : link[1..link.IndexOf('>')]);
        }
    }

    private sealed class MessageQueryRecorder : DbCommandInterceptor
    {
        public List<(string Sql, object?[] ParameterValues)> Queries { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM [BookingChatMessage]", StringComparison.Ordinal))
                Queries.Add((command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => p.Value).ToArray()));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static Booking CreateBooking(Guid customerId, Guid providerId) =>
        new() { CustomerId = customerId, ProviderId = providerId, ServiceName = "Synthetic chat history fixture" };

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static string CreateToken(string issuer, string subject, SecurityKey key) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Guid id, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nearfix/bookings/{id}/messages");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static void AssertMessage(JsonElement item, BookingChatMessage expected, string? role)
    {
        Assert.Equal(new[] { "createdAtUtc", "messageId", "senderRole", "text" },
            item.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expected.Id, item.GetProperty("messageId").GetGuid());
        Assert.Equal(role, item.GetProperty("senderRole").GetString());
        Assert.Equal(expected.Text, item.GetProperty("text").GetString());
        Assert.True(expected.CreatedAtUtc.ToUniversalTime().EqualsExact(item.GetProperty("createdAtUtc").GetDateTimeOffset()));
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_MESSAGE_HISTORY_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
