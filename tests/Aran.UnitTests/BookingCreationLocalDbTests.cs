using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingCreationLocalDbTests
{
    internal const string Audience = "nearfix-booking-create-localdb-test";

    [DisposableLocalDbFact]
    public async Task Post_SavesOnlyAnEligibleRequestFromAMappedCustomer()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var customerId = Guid.NewGuid();
        var bodyCustomerId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var serviceName = $"Synthetic service {Guid.NewGuid():N}";
        const string serviceArea = "synthetic-booking-area";
        var profile = new ProviderProfileInput(
            new ProviderCandidate(providerId, [categoryId], [new ResolvedServiceArea(serviceArea)]),
            "Synthetic provider", [serviceName]);
        var key = CreateSigningKey();
        var future = DateTimeOffset.UtcNow.AddDays(1);

        object Body(string area) => new
        {
            customerId = bodyCustomerId, providerId, categoryId, serviceName,
            serviceAreaKey = area, requestedAt = future
        };

        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            int originalCount;
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                originalCount = await writer.Bookings.CountAsync();
                writer.AddRange(
                    new BookingActorMapping { Issuer = issuer, Subject = "customer", ParticipantId = customerId, Role = BookingActorRole.Customer },
                    new BookingActorMapping { Issuer = issuer, Subject = "provider", ParticipantId = providerId, Role = BookingActorRole.Provider });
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
            builder.Services.AddScoped<BookingService>();
            builder.Services.AddSingleton<IBookingProviderProfileLookup>(new TestProviderLookup(profile));

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingCreation();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customerToken = CreateToken(issuer, "customer", key);
            (string? Token, HttpStatusCode Status, string Area)[] denied =
            [
                (null, HttpStatusCode.Unauthorized, serviceArea),
                (CreateToken(issuer, "customer", CreateSigningKey()), HttpStatusCode.Unauthorized, serviceArea),
                (CreateToken(issuer, "unmapped", key), HttpStatusCode.Forbidden, serviceArea),
                (CreateToken(issuer, "provider", key), HttpStatusCode.Forbidden, serviceArea),
                (customerToken, HttpStatusCode.BadRequest, "uncovered-area")
            ];

            foreach (var attempt in denied)
            {
                using var response = await PostAsync(client, attempt.Token, Body(attempt.Area));
                Assert.Equal(attempt.Status, response.StatusCode);

                await using var scope = app.Services.CreateAsyncScope();
                var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
                Assert.Equal(originalCount, await reader.Bookings.CountAsync());
            }

            using var created = await PostAsync(client, customerToken, Body(serviceArea));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var receipt = json.RootElement;
            Assert.Equal(new[] { "bookingId", "status" },
                receipt.EnumerateObject().Select(property => property.Name).Order());
            var bookingId = receipt.GetProperty("bookingId").GetGuid();
            Assert.NotEqual(Guid.Empty, bookingId);
            Assert.Equal("pending", receipt.GetProperty("status").GetString());

            await using var readScope = app.Services.CreateAsyncScope();
            var freshContext = readScope.ServiceProvider.GetRequiredService<AranDbContext>();
            var saved = await freshContext.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
            Assert.Equal(originalCount + 1, await freshContext.Bookings.CountAsync());
            Assert.Equal(customerId, saved.CustomerId);
            Assert.NotEqual(bodyCustomerId, saved.CustomerId);
            Assert.Equal("pending", saved.Status);
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(booking =>
                booking.ProviderId == providerId || booking.CategoryId == categoryId || booking.ServiceName == serviceName));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(mapping => mapping.Issuer == issuer));
        }
    }

    internal static SymmetricSecurityKey CreateSigningKey() => new(RandomNumberGenerator.GetBytes(32));

    internal static string CreateToken(string issuer, string subject, SecurityKey key) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string? token, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/nearfix/bookings")
        {
            Content = JsonContent.Create(body)
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    internal sealed class TestProviderLookup(ProviderProfileInput profile) : IBookingProviderProfileLookup
    {
        public Task<ProviderProfileInput?> FindAsync(Guid providerId, CancellationToken cancellationToken) =>
            Task.FromResult(providerId == profile.Candidate.ProviderId ? profile : null);
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_CREATION_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
