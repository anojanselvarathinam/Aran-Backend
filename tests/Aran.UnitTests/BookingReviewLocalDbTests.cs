using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Microsoft.Data.SqlClient;
using System.Text.Json;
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

public sealed class BookingReviewLocalDbTests
{
    private const string Audience = "nearfix-review-localdb-test";

    [DisposableLocalDbFact]
    public async Task Post_UsesSqlServerUniqueIndexForConcurrentReviews()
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
        Guid[] bookingIds = [normal.Id, contested.Id, unfinished.Id];
        Guid[] participantIds = [provider.Id, customerId, otherCustomerId];

        try
        {
            await using (var setup = new AranDbContext(options))
            {
                setup.Bookings.AddRange(normal, contested, unfinished);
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

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [key]);
            builder.Services.AddAuthorization();
            builder.Services.AddDbContext<AranDbContext>(db =>
                db.UseSqlServer(connectionString).AddInterceptors(pause));
            builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();
            builder.Services.AddScoped<BookingReviewService>();

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingReview();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var token = CreateToken(issuer, "customer", key);
            (Guid Id, string? Token, int Rating, HttpStatusCode Status)[] rejected =
            [
                (normal.Id, null, 5, HttpStatusCode.Unauthorized),
                (normal.Id, CreateToken(issuer, "customer", CreateSigningKey()), 5, HttpStatusCode.Unauthorized),
                (Guid.NewGuid(), token, 5, HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "unmapped", key), 5, HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "other-customer", key), 5, HttpStatusCode.NotFound),
                (normal.Id, CreateToken(issuer, "provider", key), 5, HttpStatusCode.NotFound),
                (normal.Id, token, 0, HttpStatusCode.BadRequest),
                (unfinished.Id, token, 5, HttpStatusCode.BadRequest)
            ];
            foreach (var attempt in rejected)
            {
                using var response = await PostAsync(client, attempt.Id, attempt.Token, attempt.Rating, "Rejected");
                Assert.Equal(attempt.Status, response.StatusCode);
                if (attempt.Status == HttpStatusCode.NotFound)
                {
                    Assert.Empty(await response.Content.ReadAsStringAsync());
                    Assert.Null(response.Content.Headers.ContentType);
                }
                await using var reader = new AranDbContext(options);
                Assert.False(await reader.Set<BookingReview>().AnyAsync(row => bookingIds.Contains(row.BookingId)));
            }

            using var created = await PostAsync(client, normal.Id, token, 5, "Original review");
            var originalId = await ReadReceiptAsync(created);
            var original = await ReadReviewAsync(options, normal, originalId, 5, "Original review");
            using var duplicate = await PostAsync(client, normal.Id, token, 1, "Sequential duplicate");
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Equal(original, await ReadReviewAsync(options, normal, originalId, 5, "Original review"));

            var pausedRequest = PostAsync(client, contested.Id, token, 1, "Paused review");
            Guid winningId;
            try
            {
                await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using var winner = await PostAsync(client, contested.Id, token, 4, "Winning review");
                winningId = await ReadReceiptAsync(winner);
                await ReadReviewAsync(options, contested, winningId, 4, "Winning review");
            }
            finally
            {
                pause.Resume.TrySetResult();
                using var loser = await pausedRequest;
                Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            }
            Assert.True(pause.UniqueIndexRejectedInsert);
            await ReadReviewAsync(options, contested, winningId, 4, "Winning review");
        }
        finally
        {
            await using var cleanup = new AranDbContext(options);
            var bookings = cleanup.Bookings.Where(row => bookingIds.Contains(row.Id));
            var mappings = cleanup.Set<BookingActorMapping>()
                .Where(row => row.Issuer == issuer && participantIds.Contains(row.ParticipantId));
            var reviews = cleanup.Set<BookingReview>().Where(row => bookingIds.Contains(row.BookingId));
            try
            {
                await reviews.ExecuteDeleteAsync();
                await bookings.ExecuteDeleteAsync();
            }
            finally
            {
                await mappings.ExecuteDeleteAsync();
            }

            Assert.False(await reviews.AnyAsync());
            Assert.False(await bookings.AnyAsync());
            Assert.False(await mappings.AnyAsync());
        }
    }

    [DisposableLocalDbFact]
    public async Task Get_ReturnsOnlyTheCustomersReviewWithoutChangingStoredData()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var key = CreateSigningKey();
        var reviewed = CreateBooking(Guid.NewGuid(), Guid.NewGuid());
        var unreviewed = CreateBooking(reviewed.CustomerId, reviewed.ProviderId);
        Booking[] fixtures = [reviewed, unreviewed];
        var ids = fixtures.Select(booking => booking.Id).ToArray();
        var review = new BookingReview(Guid.NewGuid(), reviewed.Id, reviewed.CustomerId, reviewed.ProviderId,
            4, "Synthetic readback comment", DateTimeOffset.UnixEpoch.AddDays(1));

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.AddRange(fixtures);
                writer.AddRange(review,
                    Mapping(issuer, "customer", reviewed.CustomerId, BookingActorRole.Customer),
                    Mapping(issuer, "other-customer", Guid.NewGuid(), BookingActorRole.Customer),
                    Mapping(issuer, "provider", reviewed.ProviderId, BookingActorRole.Provider));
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
            app.MapNearFixBookingReviewReadback();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customer = CreateToken(issuer, "customer", key);
            using var found = await GetAsync(client, reviewed.Id, customer);
            Assert.Equal(HttpStatusCode.OK, found.StatusCode);
            Assert.True(found.Headers.CacheControl?.NoStore);
            using var json = JsonDocument.Parse(await found.Content.ReadAsStringAsync());
            var body = json.RootElement;
            Assert.Equal(new[] { "comment", "createdAtUtc", "rating", "reviewId" },
                body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(review.Id, body.GetProperty("reviewId").GetGuid());
            Assert.Equal(review.Rating, body.GetProperty("rating").GetInt32());
            Assert.Equal(review.Comment, body.GetProperty("comment").GetString());
            Assert.True(review.CreatedAtUtc.EqualsExact(body.GetProperty("createdAtUtc").GetDateTimeOffset()));

            using var unauthenticated = await GetAsync(client, reviewed.Id, null);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            Assert.Equal("Bearer", Assert.Single(unauthenticated.Headers.WwwAuthenticate).Scheme);
            Assert.True(unauthenticated.Headers.CacheControl?.NoStore);

            (Guid BookingId, string Token)[] concealed =
            [
                (Guid.NewGuid(), customer),
                (unreviewed.Id, customer),
                (reviewed.Id, CreateToken(issuer, "other-customer", key)),
                (reviewed.Id, CreateToken(issuer, "provider", key))
            ];
            foreach (var (bookingId, token) in concealed)
            {
                using var denied = await GetAsync(client, bookingId, token);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                Assert.True(denied.Headers.CacheControl?.NoStore);
                Assert.Null(denied.Content.Headers.ContentType);
                Assert.Empty(await denied.Content.ReadAsStringAsync());
            }

            await using var reader = new AranDbContext(options);
            await reader.Database.UseTransactionAsync(transaction);
            var persisted = await reader.Bookings.AsNoTracking().Where(row => ids.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id);
            Assert.Equal(fixtures.Length, persisted.Count);
            foreach (var original in fixtures)
            {
                var saved = persisted[original.Id];
                Assert.Equal((original.CustomerId, original.ProviderId, original.CategoryId, original.ServiceName, original.ServiceAreaKey),
                    (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName, saved.ServiceAreaKey));
                Assert.Equal((original.Status, original.SelectedPaymentMethod, original.WorkConfirmedAtUtc,
                    original.CashAcknowledgedAtUtc, original.CompletedAtUtc),
                    (saved.Status, saved.SelectedPaymentMethod, saved.WorkConfirmedAtUtc,
                        saved.CashAcknowledgedAtUtc, saved.CompletedAtUtc));
                Assert.True(original.RequestedAt.EqualsExact(saved.RequestedAt));
                Assert.True(original.CreatedAtUtc.EqualsExact(saved.CreatedAtUtc));
            }
            var savedReview = await reader.Set<BookingReview>().AsNoTracking()
                .SingleAsync(row => ids.Contains(row.BookingId));
            Assert.Equal(review, savedReview);
            Assert.True(review.CreatedAtUtc.EqualsExact(savedReview.CreatedAtUtc));
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(row => ids.Contains(row.Id)));
            Assert.False(await reader.Set<BookingReview>().AnyAsync(row => ids.Contains(row.BookingId)));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Guid id, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nearfix/bookings/{id}/review");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static Booking CreateBooking(Guid customerId, Guid providerId) => new()
    {
        CustomerId = customerId,
        ProviderId = providerId,
        CategoryId = Guid.NewGuid(),
        ServiceName = "Synthetic review fixture",
        Status = BookingStatus.Completed,

        ServiceAreaKey = "synthetic-area",
        RequestedAt = DateTimeOffset.UtcNow.AddDays(1)
    };

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private static async Task<BookingReview> ReadReviewAsync(
        DbContextOptions<AranDbContext> options, Booking booking, Guid id, int rating, string comment)
    {
        await using var reader = new AranDbContext(options);
        var review = await reader.Set<BookingReview>().AsNoTracking().SingleAsync(row => row.BookingId == booking.Id);
        Assert.Equal((id, booking.CustomerId, booking.ProviderId, rating, comment),
            (review.Id, review.CustomerId, review.ProviderId, review.Rating, review.Comment));
        return review;
    }

    private static async Task<Guid> ReadReceiptAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("reviewId", Assert.Single(json.RootElement.EnumerateObject()).Name);
        var id = json.RootElement.GetProperty("reviewId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        return id;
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

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Guid id, string? token, int rating, string comment)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/nearfix/bookings/{id}/review")
        {
            Content = JsonContent.Create(new { rating, comment })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class PauseFirstSave(Guid bookingId) : SaveChangesInterceptor
    {
        private int _paused;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool UniqueIndexRejectedInsert { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<BookingReview>()
                .Any(row => row.Entity.BookingId == bookingId && row.State == EntityState.Added) &&
                Interlocked.Exchange(ref _paused, 1) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            UniqueIndexRejectedInsert = eventData.Exception.InnerException is SqlException sql &&
                sql.Errors.Cast<SqlError>().Any(error => error.Number == 2601 &&
                    error.Message.Contains("'IX_BookingReview_BookingId'", StringComparison.Ordinal));
            return Task.CompletedTask;
        }
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_REVIEW_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
