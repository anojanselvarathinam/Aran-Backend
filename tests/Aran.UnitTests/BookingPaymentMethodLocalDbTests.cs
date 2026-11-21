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

public sealed class BookingPaymentMethodLocalDbTests
{
    private const string Audience = "nearfix-payment-method-localdb-test";

    [DisposableLocalDbFact]
    public async Task Put_SavesBothMethodsAndPreservesSelectionOnRejection()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var customerId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var finished = new Booking { CustomerId = customerId, ProviderId = providerId, Status = BookingStatus.WorkFinished };
        var unfinished = new Booking { CustomerId = customerId, ProviderId = providerId, Status = BookingStatus.OnTheWay };
        var key = NewSigningKey();
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.AddRange(finished, unfinished);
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
            app.MapNearFixBookingPaymentMethod();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customer = CreateToken(issuer, "customer", key);
            foreach (var method in new[] { PaymentMethod.Cash, PaymentMethod.OnlineDemo })
            {
                using var response = await PutAsync(client, finished.Id, method.ToString(), customer);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                await AssertStateAsync(app, finished.Id, BookingStatus.WorkFinished, method);
            }

            (Guid Id, string Method, string? Token, HttpStatusCode Status)[] rejected =
            [
                (finished.Id, "Cash", null, HttpStatusCode.Unauthorized),
                (finished.Id, "Cash", CreateToken(issuer, "customer", NewSigningKey()), HttpStatusCode.Unauthorized),
                (Guid.NewGuid(), "Cash", customer, HttpStatusCode.NotFound),
                (finished.Id, "Cash", CreateToken(issuer, "unmapped", key), HttpStatusCode.NotFound),
                (finished.Id, "Cash", CreateToken(issuer, "other", key), HttpStatusCode.NotFound),
                (finished.Id, "Cash", CreateToken(issuer, "provider", key), HttpStatusCode.NotFound),
                (finished.Id, "Card", customer, HttpStatusCode.BadRequest),
                (unfinished.Id, "Cash", customer, HttpStatusCode.BadRequest)
            ];
            foreach (var attempt in rejected)
            {
                using var response = await PutAsync(client, attempt.Id, attempt.Method, attempt.Token);
                Assert.Equal(attempt.Status, response.StatusCode);
                if (attempt.Status == HttpStatusCode.NotFound)
                {
                    Assert.Empty(await response.Content.ReadAsStringAsync());
                    Assert.Null(response.Content.Headers.ContentType);
                }
                if (attempt.Status == HttpStatusCode.Unauthorized)
                    Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);

                await AssertStateAsync(app, finished.Id, BookingStatus.WorkFinished, PaymentMethod.OnlineDemo);
                await AssertStateAsync(app, unfinished.Id, BookingStatus.OnTheWay, null);
            }
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(row => row.Id == finished.Id || row.Id == unfinished.Id));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    [DisposableLocalDbFact]
    public async Task Put_RejectsStaleCashSelectionAfterOnlineDemoCommits()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var key = NewSigningKey();
        var booking = new Booking
        {
            CustomerId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            CategoryId = Guid.NewGuid(),
            ServiceName = "Synthetic payment-method race",
            ServiceAreaKey = "synthetic-area",
            Status = BookingStatus.WorkFinished,
            RequestedAt = DateTimeOffset.UnixEpoch.AddDays(2),
            CreatedAtUtc = DateTimeOffset.UnixEpoch,
            WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1)
        };
        Assert.Null(booking.SelectedPaymentMethod);

        try
        {
            // Commit the fixtures so the two request-scoped connections can both read them.
            await using (var writer = new AranDbContext(options))
            {
                writer.Bookings.Add(booking);
                writer.Add(new BookingActorMapping
                {
                    Issuer = issuer, Subject = "customer", ParticipantId = booking.CustomerId,
                    Role = BookingActorRole.Customer
                });
                await writer.SaveChangesAsync();
            }

            var pause = new PauseCashSave(booking.Id);
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, Audience, [key]);
            builder.Services.AddAuthorization();
            builder.Services.AddDbContext<AranDbContext>(db =>
                db.UseSqlServer(connection.ConnectionString).AddInterceptors(pause));
            builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingPaymentMethod();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var token = CreateToken(issuer, "customer", key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var staleRequest = PutAsync(client, booking.Id, "Cash", token, deadline.Token);
            var winnerConfirmed = false;
            try
            {
                await pause.Entered.Task.WaitAsync(deadline.Token);
                using var winner = await PutAsync(client, booking.Id, "OnlineDemo", token, deadline.Token)
                    .WaitAsync(deadline.Token);
                Assert.Equal(HttpStatusCode.NoContent, winner.StatusCode);
                winnerConfirmed = true;
            }
            finally
            {
                if (!winnerConfirmed)
                    deadline.Cancel();
                pause.Resume.TrySetResult();
                if (winnerConfirmed)
                {
                    using var stale = await staleRequest.WaitAsync(deadline.Token);
                    Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                }
                else
                {
                    try
                    {
                        using var stale = await staleRequest.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                    {
                        // The original failed check is reported by the caller.
                    }
                }
            }

            await using var reader = new AranDbContext(options);
            var saved = await reader.Bookings.AsNoTracking().SingleAsync(row => row.Id == booking.Id);
            Assert.Equal(PaymentMethod.OnlineDemo, saved.SelectedPaymentMethod);
            Assert.Equal((booking.CustomerId, booking.ProviderId, booking.CategoryId, booking.ServiceName, booking.ServiceAreaKey),
                (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName, saved.ServiceAreaKey));
            Assert.Equal((booking.Status, booking.WorkConfirmedAtUtc, booking.CashAcknowledgedAtUtc, booking.CompletedAtUtc),
                (saved.Status, saved.WorkConfirmedAtUtc, saved.CashAcknowledgedAtUtc, saved.CompletedAtUtc));
            Assert.True(booking.RequestedAt.EqualsExact(saved.RequestedAt));
            Assert.True(booking.CreatedAtUtc.EqualsExact(saved.CreatedAtUtc));
        }
        finally
        {
            await using var cleanup = new AranDbContext(options);
            await cleanup.Bookings.Where(row => row.Id == booking.Id && row.CustomerId == booking.CustomerId)
                .ExecuteDeleteAsync();
            await cleanup.Set<BookingActorMapping>().Where(row => row.Issuer == issuer).ExecuteDeleteAsync();
            Assert.False(await cleanup.Bookings.AnyAsync(row => row.Id == booking.Id));
            Assert.False(await cleanup.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private sealed class PauseCashSave(Guid bookingId) : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var cashUpdate = eventData.Context!.ChangeTracker.Entries<Booking>().Any(entry =>
                entry.State == EntityState.Modified && entry.Entity.Id == bookingId &&
                entry.Entity.SelectedPaymentMethod == PaymentMethod.Cash);
            if (cashUpdate)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    private static async Task AssertStateAsync(WebApplication app, Guid id, string status, PaymentMethod? method)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var booking = await reader.Bookings.AsNoTracking().SingleAsync(row => row.Id == id);
        Assert.Equal(status, booking.Status);
        Assert.Equal(method, booking.SelectedPaymentMethod);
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

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, string method, string? token, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id}/payment-method")
        {
            Content = JsonContent.Create(new { method })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, cancellationToken);
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_PAYMENT_METHOD_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database.";
        }
    }
}
