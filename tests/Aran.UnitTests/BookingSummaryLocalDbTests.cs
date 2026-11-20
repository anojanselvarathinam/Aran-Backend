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
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingSummaryLocalDbTests
{
    private const string Instance = @"(localdb)\AranVerify_2d71730aa304412da01d9243e0b57c13";
    private const string Database = "AranMigrationVerify_2d71730aa304412da01d9243e0b57c13";
    private const string Audience = "nearfix-localdb-http-test";

    [DisposableLocalDbFact]
    public async Task BookingSummary_AuthenticatesAndAuthorizesAgainstSqlServer()
    {
        await using var connection = CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var booking = new Booking
        {
            CustomerId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            ServiceName = "Synthetic repair",
            ServiceAreaKey = "synthetic-private-area",
            RequestedAt = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.FromHours(5.5))
        };
        var signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.Add(booking);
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

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingSummary();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customerToken = CreateToken(issuer, "customer", signingKey);
            var providerToken = CreateToken(issuer, "provider", signingKey);
            foreach (var token in new[] { customerToken, providerToken })
            {
                using var response = await GetAsync(client, booking.Id, token);
                await AssertSummaryAsync(response, booking);
            }

            var invalidToken = CreateToken(issuer, "customer", new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)));
            foreach (var token in new[] { null, invalidToken })
            {
                using var response = await GetAsync(client, booking.Id, token);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            }

            using var missing = await GetAsync(client, Guid.NewGuid(), customerToken);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Empty(await missing.Content.ReadAsStringAsync());

            foreach (var subject in new[] { "unmapped", "unrelated", "wrong-role" })
            {
                using var response = await GetAsync(client, booking.Id, CreateToken(issuer, subject, signingKey));
                Assert.Equal(missing.StatusCode, response.StatusCode);
                Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
                Assert.Empty(await response.Content.ReadAsStringAsync());
            }
        }
        finally
        {
            // All fixture inserts share this transaction, including the endpoint's scoped reads.
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(row => row.Id == booking.Id));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    internal static SqlConnection CreateDisposableConnection()
    {
        var connectionSettings = new SqlConnectionStringBuilder
        {
            DataSource = Instance,
            InitialCatalog = Database,
            IntegratedSecurity = true,
            ConnectTimeout = 10
        };
        return new SqlConnection(connectionSettings.ConnectionString);
    }


    internal static async Task VerifyDisposableTargetAsync(
        SqlConnection connection, DbContextOptions<AranDbContext> options)
    {
        Assert.Equal(Database, connection.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(int, SERVERPROPERTY('IsLocalDB'));";
        Assert.Equal(1, await command.ExecuteScalarAsync());

        await using var context = new AranDbContext(options);
        Assert.Equal(
            new[] { "20261119095317_InitialSqlServerSchema", "20261119100731_AddNearFixBookingActorMappings" },
            await context.Database.GetAppliedMigrationsAsync());

        command.CommandText = """
            SELECT COUNT(*) FROM [dbo].[Bookings] b
            WHERE b.ServiceName = N'Disposable verification service'
            AND (SELECT COUNT(*) FROM [dbo].[BookingChatMessage] c WHERE c.BookingId = b.Id) = 2
            AND (SELECT COUNT(*) FROM [dbo].[BookingReview] r WHERE r.BookingId = b.Id) = 1;
            """;
        Assert.Equal(1, await command.ExecuteScalarAsync());
    }

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static string CreateToken(string issuer, string subject, SecurityKey key)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            IssuedAt = now,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Guid bookingId, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nearfix/bookings/{bookingId}");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    internal static async Task AssertSummaryAsync(HttpResponseMessage response, Booking booking)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary = json.RootElement;
        Assert.Equal(new[] { "bookingId", "requestedAt", "serviceName", "status" },
            summary.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(booking.Id, summary.GetProperty("bookingId").GetGuid());
        Assert.Equal(booking.ServiceName, summary.GetProperty("serviceName").GetString());
        Assert.True(booking.RequestedAt.EqualsExact(summary.GetProperty("requestedAt").GetDateTimeOffset()));
        Assert.Equal("Pending provider confirmation", summary.GetProperty("status").GetString());
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
