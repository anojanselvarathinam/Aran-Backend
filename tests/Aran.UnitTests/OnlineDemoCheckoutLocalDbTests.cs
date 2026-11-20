using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class OnlineDemoCheckoutLocalDbTests
{
    private const string Audience = "nearfix-online-demo-localdb-test";

    [DisposableLocalDbFact]
    public async Task Post_SimulatesOnlyEligibleBookingsWithoutChangingStoredState()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var customerId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        Booking CreateBooking(string status, PaymentMethod? method) =>
            new() { CustomerId = customerId, ProviderId = providerId, Status = status, SelectedPaymentMethod = method };

        var online = CreateBooking(BookingStatus.WorkFinished, PaymentMethod.OnlineDemo);
        var cash = CreateBooking(BookingStatus.WorkFinished, PaymentMethod.Cash);
        var unselected = CreateBooking(BookingStatus.WorkFinished, null);
        var unfinished = CreateBooking(BookingStatus.OnTheWay, PaymentMethod.OnlineDemo);
        Booking[] fixtures = [online, cash, unselected, unfinished];
        var ids = fixtures.Select(booking => booking.Id).ToArray();
        var key = NewSigningKey();
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.AddRange(fixtures);
                writer.AddRange(
                    new BookingActorMapping { Issuer = issuer, Subject = "customer", ParticipantId = customerId, Role = BookingActorRole.Customer },
                    new BookingActorMapping { Issuer = issuer, Subject = "provider", ParticipantId = providerId, Role = BookingActorRole.Provider },
                    new BookingActorMapping { Issuer = issuer, Subject = "other", ParticipantId = Guid.NewGuid(), Role = BookingActorRole.Customer });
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
            app.MapNearFixOnlineDemoCheckout();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customer = CreateToken(issuer, "customer", key);
            using var success = await PostAsync(client, online.Id, customer);
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            using var json = JsonDocument.Parse(await success.Content.ReadAsStringAsync());
            var result = json.RootElement;
            Assert.Equal(new[] { "bookingId", "status" }, result.EnumerateObject().Select(property => property.Name).Order());
            Assert.Equal(online.Id, result.GetProperty("bookingId").GetGuid());
            Assert.Equal("Simulated", result.GetProperty("status").GetString());
            await AssertStateAsync(app, fixtures);

            (Guid Id, string? Token, HttpStatusCode Status)[] rejected =
            [
                (online.Id, null, HttpStatusCode.Unauthorized),
                (online.Id, CreateToken(issuer, "customer", NewSigningKey()), HttpStatusCode.Unauthorized),
                (Guid.NewGuid(), customer, HttpStatusCode.NotFound),
                (online.Id, CreateToken(issuer, "unmapped", key), HttpStatusCode.NotFound),
                (online.Id, CreateToken(issuer, "other", key), HttpStatusCode.NotFound),
                (online.Id, CreateToken(issuer, "provider", key), HttpStatusCode.NotFound),
                (cash.Id, customer, HttpStatusCode.BadRequest),
                (unselected.Id, customer, HttpStatusCode.BadRequest),
                (unfinished.Id, customer, HttpStatusCode.BadRequest)
            ];
            foreach (var attempt in rejected)
            {
                using var response = await PostAsync(client, attempt.Id, attempt.Token);
                Assert.Equal(attempt.Status, response.StatusCode);
                Assert.Empty(await response.Content.ReadAsStringAsync());
                if (attempt.Status == HttpStatusCode.NotFound)
                    Assert.Null(response.Content.Headers.ContentType);
                if (attempt.Status == HttpStatusCode.Unauthorized)
                    Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);

                await AssertStateAsync(app, fixtures);
            }
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(row => ids.Contains(row.Id)));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static async Task AssertStateAsync(WebApplication app, Booking[] expected)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var ids = expected.Select(booking => booking.Id).ToArray();
        var saved = await reader.Bookings.AsNoTracking().Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id);
        Assert.Equal(expected.Length, saved.Count);
        foreach (var booking in expected)
        {
            var row = saved[booking.Id];
            Assert.Equal((booking.Status, booking.SelectedPaymentMethod, booking.WorkConfirmedAtUtc,
                booking.CashAcknowledgedAtUtc, booking.CompletedAtUtc),
                (row.Status, row.SelectedPaymentMethod, row.WorkConfirmedAtUtc, row.CashAcknowledgedAtUtc, row.CompletedAtUtc));
        }
    }

    private static SymmetricSecurityKey NewSigningKey() => new(RandomNumberGenerator.GetBytes(32));

    private static string CreateToken(string issuer, string subject, SecurityKey key) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Guid id, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{id}/online-demo-checkout");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_ONLINE_DEMO_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
