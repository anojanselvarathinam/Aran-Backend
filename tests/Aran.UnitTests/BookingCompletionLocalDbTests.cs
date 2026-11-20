using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingCompletionLocalDbTests
{
    private static readonly DateTimeOffset Epoch = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
    private const string Audience = "nearfix-completion-localdb-test";

    [DisposableLocalDbFact]
    public async Task Put_CompletesEligibleBookingsAndRechecksConcurrentChanges()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        var connectionString = connection.ConnectionString;
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connectionString).Options;
        await connection.OpenAsync();
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var provider = new BookingActor(Guid.NewGuid(), BookingActorRole.Provider);
        var customerId = Guid.NewGuid();
        var otherCustomerId = Guid.NewGuid();
        var normal = CreateBooking(customerId, provider.Id);
        var contested = CreateBooking(customerId, provider.Id);
        var unfinished = CreateBooking(customerId, provider.Id);
        unfinished.Status = BookingStatus.OnTheWay;
        var prerequisiteRace = CreateBooking(customerId, provider.Id);
        var missingCash = CreateBooking(customerId, provider.Id);
        missingCash.CashAcknowledgedAtUtc = null;
        var online = CreateBooking(customerId, provider.Id);
        online.CashAcknowledgedAtUtc = null;
        online.SelectedPaymentMethod = PaymentMethod.OnlineDemo;
        Guid[] bookingIds = [normal.Id, contested.Id, unfinished.Id, prerequisiteRace.Id, missingCash.Id, online.Id];
        Guid[] participantIds = [provider.Id, customerId, otherCustomerId];

        try
        {
            await using (var setup = new AranDbContext(options))
            {
                setup.Bookings.AddRange(normal, contested, unfinished, prerequisiteRace, missingCash, online);
                setup.AddRange(
                    Mapping(issuer, "provider", provider.Id, BookingActorRole.Provider),
                    Mapping(issuer, "customer", customerId, BookingActorRole.Customer),
                    Mapping(issuer, "other-customer", otherCustomerId, BookingActorRole.Customer),
                    Mapping(issuer, "wrong-role", customerId, BookingActorRole.Provider));
                // Commit only these fixtures so the competing request can use its own connection.
                await setup.SaveChangesAsync();
            }

            var key = CreateSigningKey();
            var pause = new PauseFirstSave(contested.Id);
            var prerequisitePause = new PauseFirstSave(prerequisiteRace.Id);

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [key]);
            builder.Services.AddAuthorization();
            builder.Services.AddDbContext<AranDbContext>(db =>
                db.UseSqlServer(connectionString).AddInterceptors(pause, prerequisitePause));
            builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();
            builder.Services.AddSingleton<TimeProvider>(new SteppingClock());
            builder.Services.AddScoped<BookingCompletionService>();

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingCompletion();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var token = CreateToken(issuer, "customer", key);
            (Guid Id, string? Token, HttpStatusCode Status)[] rejected =
            [
                (normal.Id, null, HttpStatusCode.Unauthorized),
                (normal.Id, CreateToken(issuer, "customer", CreateSigningKey()), HttpStatusCode.Unauthorized),
                (Guid.NewGuid(), token, HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "unmapped", key), HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "provider", key), HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "other-customer", key), HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "wrong-role", key), HttpStatusCode.NotFound),
                (unfinished.Id, token, HttpStatusCode.BadRequest),
                (missingCash.Id, token, HttpStatusCode.BadRequest)
            ];
            foreach (var attempt in rejected)
            {
                using var response = await PutAsync(client, attempt.Id, attempt.Token);
                Assert.Equal(attempt.Status, response.StatusCode);
                Assert.Empty(await response.Content.ReadAsStringAsync());
                if (attempt.Status == HttpStatusCode.NotFound)
                    Assert.Null(response.Content.Headers.ContentType);
                if (attempt.Status == HttpStatusCode.Unauthorized)
                    Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
                await AssertStateAsync(options, normal, null);
                await AssertStateAsync(options, contested, null);
                await AssertStateAsync(options, unfinished, null);
                await AssertStateAsync(options, missingCash, null);
                await AssertStateAsync(options, prerequisiteRace, null);
            }

            var original = Epoch.AddSeconds(1);
            using var confirmed = await PutAsync(client, normal.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
            await AssertStateAsync(options, normal, original);
            using var repeat = await PutAsync(client, normal.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
            await AssertStateAsync(options, normal, original);

            var pausedRequest = PutAsync(client, contested.Id, token);
            var winningTimestamp = Epoch.AddSeconds(3);
            try
            {
                var pausedTimestamp = await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(Epoch.AddSeconds(2), pausedTimestamp);
                using var winner = await PutAsync(client, contested.Id, token);
                Assert.Equal(HttpStatusCode.NoContent, winner.StatusCode);
                await AssertStateAsync(options, contested, winningTimestamp);
            }
            finally
            {
                pause.Resume.TrySetResult();
                using var resumed = await pausedRequest;
                Assert.Equal(HttpStatusCode.NoContent, resumed.StatusCode);
            }
            await AssertStateAsync(options, contested, winningTimestamp);

            var prerequisiteRequest = PutAsync(client, prerequisiteRace.Id, token);
            try
            {
                Assert.Equal(Epoch.AddSeconds(4), await prerequisitePause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15)));
                await using var writer = new AranDbContext(options);
                var booking = await writer.Bookings.SingleAsync(row => row.Id == prerequisiteRace.Id);
                booking.CashAcknowledgedAtUtc = null;
                await writer.SaveChangesAsync();
                prerequisiteRace.CashAcknowledgedAtUtc = null;
            }
            finally
            {
                prerequisitePause.Resume.TrySetResult();
                using var stale = await prerequisiteRequest;
                Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            }
            await AssertStateAsync(options, prerequisiteRace, null);

            using var onlineResult = await PutAsync(client, online.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, onlineResult.StatusCode);
            await AssertStateAsync(options, online, Epoch.AddSeconds(5));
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
        ServiceName = "Synthetic completion fixture",
        Status = BookingStatus.WorkFinished,
        SelectedPaymentMethod = PaymentMethod.Cash,
        WorkConfirmedAtUtc = Epoch.AddMinutes(-2),
        CashAcknowledgedAtUtc = Epoch.AddMinutes(-1),
        ServiceAreaKey = "synthetic-area",
        RequestedAt = DateTimeOffset.UtcNow.AddDays(1)
    };

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static async Task AssertStateAsync(
        DbContextOptions<AranDbContext> options, Booking fixture, DateTimeOffset? timestamp)
    {
        await using var reader = new AranDbContext(options);
        var saved = await reader.Bookings.AsNoTracking().SingleAsync(row => row.Id == fixture.Id);
        Assert.Equal(timestamp, saved.CompletedAtUtc);
        if (timestamp is { } expected)
            Assert.True(expected.EqualsExact(saved.CompletedAtUtc!.Value));
        Assert.Equal(timestamp.HasValue ? BookingStatus.Completed : fixture.Status, saved.Status);
        Assert.Equal(fixture.SelectedPaymentMethod, saved.SelectedPaymentMethod);
        Assert.Equal(fixture.WorkConfirmedAtUtc, saved.WorkConfirmedAtUtc);
        Assert.Equal(fixture.CashAcknowledgedAtUtc, saved.CashAcknowledgedAtUtc);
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

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid id, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id}/completion")
        {
            Content = JsonContent.Create(new { completedAtUtc = DateTimeOffset.UnixEpoch })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class SteppingClock : TimeProvider
    {
        private int _seconds;
        public override DateTimeOffset GetUtcNow() => Epoch.AddSeconds(Interlocked.Increment(ref _seconds));
    }

    private sealed class PauseFirstSave(Guid bookingId) : SaveChangesInterceptor
    {
        private int _paused;
        public TaskCompletionSource<DateTimeOffset> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var entry = eventData.Context!.ChangeTracker.Entries<Booking>()
                .SingleOrDefault(row => row.Entity.Id == bookingId && row.State == EntityState.Modified);
            if (entry is not null && Interlocked.Exchange(ref _paused, 1) == 0)
            {
                var timestamp = entry.Property(row => row.CompletedAtUtc);
                Assert.Null(timestamp.OriginalValue);
                Entered.TrySetResult(timestamp.CurrentValue!.Value);
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_COMPLETION_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
