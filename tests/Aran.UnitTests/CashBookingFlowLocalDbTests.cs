using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Aran.Api.Modules.NearFix.Payments;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed class CashBookingFlowLocalDbTests
{
    [DisposableLocalDbFact("ARAN_RUN_CASH_FLOW_LOCALDB_HTTP_TEST")]
    public Task CashBooking_CompletesThroughHttpAndSavesReview() => RunFlowAsync(PaymentMethod.Cash);

    [DisposableLocalDbFact("ARAN_RUN_ONLINE_DEMO_FLOW_LOCALDB_HTTP_TEST")]
    public Task OnlineDemoBooking_CompletesThroughHttpWithoutCashAcknowledgment() => RunFlowAsync(PaymentMethod.OnlineDemo);

    private static async Task RunFlowAsync(PaymentMethod method)
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var customerId = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var serviceName = $"Synthetic {method} flow {Guid.NewGuid():N}";
        const string area = "synthetic-booking-flow-area";
        var requestedAt = DateTimeOffset.UtcNow.AddDays(1);
        var profile = new ProviderProfileInput(
            new ProviderCandidate(providerId, [categoryId], [new ResolvedServiceArea(area)]),
            "Synthetic provider", [serviceName]);
        var key = BookingCreationLocalDbTests.CreateSigningKey();
        Guid bookingId = Guid.Empty;

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var seed = new AranDbContext(options))
            {
                await seed.Database.UseTransactionAsync(transaction);
                seed.AddRange(
                    new BookingActorMapping { Issuer = issuer, Subject = "customer", ParticipantId = customerId, Role = BookingActorRole.Customer },
                    new BookingActorMapping { Issuer = issuer, Subject = "provider", ParticipantId = providerId, Role = BookingActorRole.Provider });
                await seed.SaveChangesAsync();
            }

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddTrustedJwtBearer(issuer, BookingCreationLocalDbTests.Audience, [key]);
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
            builder.Services.AddScoped<BookingConfirmationService>();
            builder.Services.AddScoped<BookingCompletionService>();
            builder.Services.AddScoped<BookingReviewService>();
            builder.Services.AddSingleton<IBookingProviderProfileLookup>(new BookingCreationLocalDbTests.TestProviderLookup(profile));

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixBookingCreation();
            app.MapNearFixBookingSummary();
            app.MapNearFixBookingStatus();
            app.MapNearFixBookingPaymentMethod();
            if (method == PaymentMethod.OnlineDemo)
                app.MapNearFixOnlineDemoCheckout();
            app.MapNearFixWorkConfirmation();
            app.MapNearFixCashAcknowledgment();
            app.MapNearFixBookingCompletion();
            app.MapNearFixBookingReview();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customer = BookingCreationLocalDbTests.CreateToken(issuer, "customer", key);
            var provider = BookingCreationLocalDbTests.CreateToken(issuer, "provider", key);
            const string bookingsPath = "/api/nearfix/bookings";
            using (var created = await SendAsync(client, "Create booking", HttpMethod.Post, bookingsPath, customer,
                HttpStatusCode.Created, new { providerId, categoryId, serviceName, serviceAreaKey = area, requestedAt }))
            {
                using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
                bookingId = json.RootElement.GetProperty("bookingId").GetGuid();
                Assert.NotEqual(Guid.Empty, bookingId);
            }

            var path = $"{bookingsPath}/{bookingId}";
            using (var summary = await SendAsync(client, "Read booking summary", HttpMethod.Get, path, customer, HttpStatusCode.OK))
            {
                using var json = JsonDocument.Parse(await summary.Content.ReadAsStringAsync());
                Assert.Equal(bookingId, json.RootElement.GetProperty("bookingId").GetGuid());
                Assert.Equal(serviceName, json.RootElement.GetProperty("serviceName").GetString());
                Assert.Equal("Pending provider confirmation", json.RootElement.GetProperty("status").GetString());
            }

            foreach (var status in new[] { BookingStatus.ProviderConfirmed, BookingStatus.OnTheWay, BookingStatus.WorkFinished })
            {
                using var advanced = await SendAsync(client, $"Advance to {status}", HttpMethod.Patch, path + "/status",
                    provider, HttpStatusCode.NoContent, new { status });
            }

            using var selected = await SendAsync(client, $"Select {method}", HttpMethod.Put, path + "/payment-method", customer,
                HttpStatusCode.NoContent, new { method = method.ToString() });

            if (method == PaymentMethod.OnlineDemo)
            {
                var before = await ReadBookingAsync(app, bookingId);
                Assert.Equal(BookingStatus.WorkFinished, before.Status);
                Assert.Equal(PaymentMethod.OnlineDemo, before.SelectedPaymentMethod);
                Assert.Null(before.WorkConfirmedAtUtc);
                Assert.Null(before.CashAcknowledgedAtUtc);
                Assert.Null(before.CompletedAtUtc);

                using var checkout = await SendAsync(client, "Run demo checkout", HttpMethod.Post,
                    path + "/online-demo-checkout", customer, HttpStatusCode.OK);
                using var json = JsonDocument.Parse(await checkout.Content.ReadAsStringAsync());
                var result = json.RootElement;
                Assert.Equal(new[] { "bookingId", "status" }, result.EnumerateObject().Select(property => property.Name).Order());
                Assert.Equal(bookingId, result.GetProperty("bookingId").GetGuid());
                Assert.Equal("Simulated", result.GetProperty("status").GetString());
                await AssertUnchangedAsync(app, before);

                using var early = await SendAsync(client, "Reject completion before work confirmation", HttpMethod.Put,
                    path + "/completion", customer, HttpStatusCode.BadRequest);
                await AssertUnchangedAsync(app, before);

                using var cash = await SendAsync(client, "Reject cash acknowledgment for OnlineDemo", HttpMethod.Put,
                    path + "/cash-acknowledgment", provider, HttpStatusCode.BadRequest);
                await AssertUnchangedAsync(app, before);
            }

            using var confirmed = await SendAsync(client, "Confirm work", HttpMethod.Put, path + "/work-confirmation",
                customer, HttpStatusCode.NoContent);
            if (method == PaymentMethod.Cash)
            {
                using var early = await SendAsync(client, "Reject completion before cash acknowledgment", HttpMethod.Put,
                    path + "/completion", customer, HttpStatusCode.BadRequest);
                var booking = await ReadBookingAsync(app, bookingId);
                Assert.Equal(BookingStatus.WorkFinished, booking.Status);
                Assert.NotNull(booking.WorkConfirmedAtUtc);
                Assert.Null(booking.CashAcknowledgedAtUtc);
                Assert.Null(booking.CompletedAtUtc);

                using var acknowledged = await SendAsync(client, "Acknowledge cash", HttpMethod.Put, path + "/cash-acknowledgment",
                    provider, HttpStatusCode.NoContent);
            }

            using var completed = await SendAsync(client, "Complete booking", HttpMethod.Put, path + "/completion",
                customer, HttpStatusCode.NoContent);
            var comment = $"Synthetic {method} flow review";
            using var reviewed = await SendAsync(client, "Submit review", HttpMethod.Post, path + "/review",
                customer, HttpStatusCode.Created, new { rating = 5, comment });
            using var reviewReceipt = JsonDocument.Parse(await reviewed.Content.ReadAsStringAsync());
            var reviewId = reviewReceipt.RootElement.GetProperty("reviewId").GetGuid();

            await using var finalScope = app.Services.CreateAsyncScope();
            var final = finalScope.ServiceProvider.GetRequiredService<AranDbContext>();
            var saved = await final.Bookings.AsNoTracking().SingleAsync(row => row.Id == bookingId);
            Assert.Equal((customerId, providerId), (saved.CustomerId, saved.ProviderId));
            Assert.Equal(BookingStatus.Completed, saved.Status);
            Assert.Equal(method, saved.SelectedPaymentMethod);
            foreach (var timestamp in new[] { saved.WorkConfirmedAtUtc, saved.CompletedAtUtc })
            {
                Assert.NotNull(timestamp);
                Assert.Equal(TimeSpan.Zero, timestamp.Value.Offset);
            }
            if (method == PaymentMethod.OnlineDemo)
                Assert.Null(saved.CashAcknowledgedAtUtc);
            else
            {
                Assert.NotNull(saved.CashAcknowledgedAtUtc);
                Assert.Equal(TimeSpan.Zero, saved.CashAcknowledgedAtUtc.Value.Offset);
            }
            var review = await final.Set<BookingReview>().AsNoTracking().SingleAsync(row => row.BookingId == bookingId);
            Assert.Equal((reviewId, customerId, providerId, 5, comment),
                (review.Id, review.CustomerId, review.ProviderId, review.Rating, review.Comment));
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Set<BookingReview>().AnyAsync(row => row.BookingId == bookingId || row.CustomerId == customerId));
            Assert.False(await reader.Bookings.AnyAsync(row => row.Id == bookingId || row.CustomerId == customerId));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static async Task<Booking> ReadBookingAsync(WebApplication app, Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        return await reader.Bookings.AsNoTracking().SingleAsync(row => row.Id == id);
    }

    private static async Task AssertUnchangedAsync(WebApplication app, Booking before)
    {
        var after = await ReadBookingAsync(app, before.Id);
        Assert.Equal((before.CustomerId, before.ProviderId, before.CategoryId, before.ServiceName,
            before.ServiceAreaKey, before.RequestedAt, before.CreatedAtUtc),
            (after.CustomerId, after.ProviderId, after.CategoryId, after.ServiceName,
            after.ServiceAreaKey, after.RequestedAt, after.CreatedAtUtc));
        Assert.Equal((before.Status, before.SelectedPaymentMethod, before.WorkConfirmedAtUtc,
            before.CashAcknowledgedAtUtc, before.CompletedAtUtc),
            (after.Status, after.SelectedPaymentMethod, after.WorkConfirmedAtUtc,
            after.CashAcknowledgedAtUtc, after.CompletedAtUtc));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string step, HttpMethod method, string path, string token, HttpStatusCode expected, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        var response = await client.SendAsync(request);
        var actual = response.StatusCode;
        if (actual != expected)
            response.Dispose();
        Assert.True(actual == expected, $"{step}: expected HTTP {(int)expected}, got {(int)actual}.");
        return response;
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
