using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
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

public sealed class BookingStatusLocalDbTests
{
    private const string Audience = "nearfix-booking-status-localdb-test";

    [DisposableLocalDbFact]
    public async Task Patch_EnforcesAccessAndTransitionsAndRejectsARealStaleWrite()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        var connectionString = connection.ConnectionString;
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connectionString).Options;
        await connection.OpenAsync();
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var provider = new BookingActor(Guid.NewGuid(), BookingActorRole.Provider);
        var customerId = Guid.NewGuid();
        var otherProviderId = Guid.NewGuid();
        var normal = CreateBooking(customerId, provider.Id);
        var contested = CreateBooking(customerId, provider.Id);
        Guid[] bookingIds = [normal.Id, contested.Id];
        Guid[] participantIds = [provider.Id, customerId, otherProviderId];

        try
        {
            await using (var setup = new AranDbContext(options))
            {
                setup.Bookings.AddRange(normal, contested);
                setup.AddRange(
                    Mapping(issuer, "provider", provider.Id, BookingActorRole.Provider),
                    Mapping(issuer, "customer", customerId, BookingActorRole.Customer),
                    Mapping(issuer, "other-provider", otherProviderId, BookingActorRole.Provider),
                    Mapping(issuer, "wrong-role", provider.Id, BookingActorRole.Customer));
                // Commit only these fixtures so the competing request can use its own connection.
                await setup.SaveChangesAsync();
            }

            var key = CreateSigningKey();
            var competitor = new CompetingStatusUpdate(options, contested.Id, provider);
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [key]);
            builder.Services.AddAuthorization();
            builder.Services.AddDbContext<AranDbContext>(db =>
                db.UseSqlServer(connectionString).AddInterceptors(competitor));
            builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingStatus();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var token = CreateToken(issuer, "provider", key);
            foreach (var invalidToken in new[] { null, CreateToken(issuer, "provider", CreateSigningKey()) })
            {
                using var response = await PatchAsync(client, normal.Id, BookingStatus.ProviderConfirmed, invalidToken);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            }

            using var missing = await PatchAsync(client, Guid.NewGuid(), BookingStatus.ProviderConfirmed, token);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Empty(await missing.Content.ReadAsStringAsync());
            foreach (var subject in new[] { "unmapped", "customer", "other-provider", "wrong-role" })
            {
                using var response = await PatchAsync(client, normal.Id, BookingStatus.ProviderConfirmed,
                    CreateToken(issuer, subject, key));
                Assert.Equal(missing.StatusCode, response.StatusCode);
                Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
                Assert.Empty(await response.Content.ReadAsStringAsync());
            }

            using var skipped = await PatchAsync(client, normal.Id, BookingStatus.OnTheWay, token);
            Assert.Equal(HttpStatusCode.BadRequest, skipped.StatusCode);
            Assert.Equal(BookingStatus.Pending, await ReadStatusAsync(options, normal.Id));

            using var advanced = await PatchAsync(client, normal.Id, BookingStatus.ProviderConfirmed, token);
            Assert.Equal(HttpStatusCode.NoContent, advanced.StatusCode);
            Assert.Equal(BookingStatus.ProviderConfirmed, await ReadStatusAsync(options, normal.Id));

            using var stale = await PatchAsync(client, contested.Id, BookingStatus.ProviderConfirmed, token);
            Assert.True(competitor.Committed);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(BookingStatus.OnTheWay, await ReadStatusAsync(options, contested.Id));
        }
        finally
        {
            await using var cleanup = new AranDbContext(options);
            var bookings = cleanup.Bookings.Where(row => bookingIds.Contains(row.Id));
            var mappings = cleanup.Set<BookingActorMapping>()
                .Where(row => row.Issuer == issuer && participantIds.Contains(row.ParticipantId));
            try
            {
                await bookings.ExecuteDeleteAsync();
            }
            finally
            {
                await mappings.ExecuteDeleteAsync();
            }

            Assert.False(await bookings.AnyAsync());
            Assert.False(await mappings.AnyAsync());
        }
    }

    private static Booking CreateBooking(Guid customerId, Guid providerId) => new()
    {
        CustomerId = customerId,
        ProviderId = providerId,
        CategoryId = Guid.NewGuid(),
        ServiceName = "Synthetic progress fixture",
        ServiceAreaKey = "synthetic-area",
        RequestedAt = DateTimeOffset.UtcNow.AddDays(1)
    };

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static async Task<string> ReadStatusAsync(DbContextOptions<AranDbContext> options, Guid id)
    {
        await using var reader = new AranDbContext(options);
        return await reader.Bookings.AsNoTracking().Where(row => row.Id == id)
            .Select(row => row.Status).SingleAsync();
    }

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

    private static async Task<HttpResponseMessage> PatchAsync(
        HttpClient client, Guid id, string status, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/nearfix/bookings/{id}/status")
        {
            Content = JsonContent.Create(new { status })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class CompetingStatusUpdate(
        DbContextOptions<AranDbContext> options, Guid bookingId, BookingActor provider) : SaveChangesInterceptor
    {
        public bool Committed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var requestEntry = eventData.Context!.ChangeTracker.Entries<Booking>()
                .SingleOrDefault(entry => entry.Entity.Id == bookingId && entry.State == EntityState.Modified);
            if (requestEntry is null)
                return result;

            Assert.False(Committed);
            var requestStatus = requestEntry.Property(row => row.Status);
            Assert.Equal(BookingStatus.Pending, requestStatus.OriginalValue);
            Assert.Equal(BookingStatus.ProviderConfirmed, requestStatus.CurrentValue);

            // This context uses a separate SQL connection and has no interceptor.
            await using var winner = new AranDbContext(options);
            await using var transaction = await winner.Database.BeginTransactionAsync(cancellationToken);
            var booking = await winner.Bookings.SingleAsync(row => row.Id == bookingId, cancellationToken);
            BookingProgressService.Advance(booking, provider, BookingStatus.ProviderConfirmed);
            await winner.SaveChangesAsync(cancellationToken);
            BookingProgressService.Advance(booking, provider, BookingStatus.OnTheWay);
            await winner.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            Committed = true;

            // Allow the request's real SQL UPDATE to run with its stale original status.
            return result;
        }
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_STATUS_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
