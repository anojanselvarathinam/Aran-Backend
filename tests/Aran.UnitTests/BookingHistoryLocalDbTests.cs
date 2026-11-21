using System.Data.SqlTypes;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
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
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingHistoryLocalDbTests
{
    [DisposableLocalDbFact]
    public async Task History_PagesBySqlServerOrderWithinEachActorScope()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        var key = BookingCreationLocalDbTests.CreateSigningKey();
        var customer = Guid.NewGuid();
        var provider = Guid.NewGuid();
        var otherCustomer = Guid.NewGuid();
        var otherProvider = Guid.NewGuid();
        var instant = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var first = CreateBooking(customer, provider, instant);
        first.Id = Guid.Parse($"00000001-0000-0000-0000-{suffix}01");
        var second = CreateBooking(customer, provider, instant.ToOffset(TimeSpan.FromHours(5.5)));
        second.Id = Guid.Parse($"00000000-0000-0000-0000-{suffix}02");
        Assert.True(first.Id.CompareTo(second.Id) > 0);
        Assert.True(new SqlGuid(first.Id).CompareTo(new SqlGuid(second.Id)) < 0);
        var older = CreateBooking(customer, provider, instant.AddMinutes(-1));
        var customerOnly = CreateBooking(customer, otherProvider, instant.AddMinutes(1));
        var providerOnly = CreateBooking(otherCustomer, provider, instant.AddMinutes(2));
        Booking[] fixtures = [second, older, providerOnly, first, customerOnly];
        var fixtureIds = fixtures.Select(booking => booking.Id).ToArray();

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.Bookings.AddRange(fixtures);
                writer.AddRange(
                    Mapping(issuer, "customer", customer, BookingActorRole.Customer),
                    Mapping(issuer, "other-customer", otherCustomer, BookingActorRole.Customer),
                    Mapping(issuer, "provider", provider, BookingActorRole.Provider),
                    Mapping(issuer, "other-provider", otherProvider, BookingActorRole.Provider));
                await writer.SaveChangesAsync();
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

            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapNearFixCustomerBookingHistory();
            app.MapNearFixProviderBookingHistory();
            await app.StartAsync();

            using var client = app.GetTestClient();
            await AssertHistoryAsync(client, "/api/nearfix/bookings",
                BookingCreationLocalDbTests.CreateToken(issuer, "customer", key),
                BookingCreationLocalDbTests.CreateToken(issuer, "other-customer", key),
                [customerOnly, first, second, older], providerOnly);
            await AssertHistoryAsync(client, "/api/nearfix/provider/bookings",
                BookingCreationLocalDbTests.CreateToken(issuer, "provider", key),
                BookingCreationLocalDbTests.CreateToken(issuer, "other-provider", key),
                [providerOnly, first, second, older], customerOnly);

            await using var reader = new AranDbContext(options);
            await reader.Database.UseTransactionAsync(transaction);
            var saved = await reader.Bookings.AsNoTracking()
                .Where(booking => fixtureIds.Contains(booking.Id)).ToDictionaryAsync(booking => booking.Id);
            Assert.Equal(fixtures.Length, saved.Count);
            foreach (var booking in fixtures)
            {
                var row = saved[booking.Id];
                Assert.Equal((booking.CustomerId, booking.ProviderId, booking.CategoryId, booking.ServiceName, booking.ServiceAreaKey),
                    (row.CustomerId, row.ProviderId, row.CategoryId, row.ServiceName, row.ServiceAreaKey));
                Assert.Equal((booking.Status, booking.SelectedPaymentMethod, booking.WorkConfirmedAtUtc,
                    booking.CashAcknowledgedAtUtc, booking.CompletedAtUtc),
                    (row.Status, row.SelectedPaymentMethod, row.WorkConfirmedAtUtc, row.CashAcknowledgedAtUtc, row.CompletedAtUtc));
                Assert.True(booking.RequestedAt.EqualsExact(row.RequestedAt));
                Assert.True(booking.CreatedAtUtc.EqualsExact(row.CreatedAtUtc));
            }
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(booking => fixtureIds.Contains(booking.Id)));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(mapping => mapping.Issuer == issuer));
        }
    }

    private static async Task AssertHistoryAsync(HttpClient client, string path, string token, string otherToken,
        Booking[] expected, Booking otherBooking)
    {
        using var full = await GetAsync(client, path + "?limit=100", token);
        await AssertPageAsync(full, expected);
        Assert.False(full.Headers.Contains("Link"));
        using var other = await GetAsync(client, path, otherToken);
        await AssertPageAsync(other, [otherBooking]);

        var nextPath = path + "?limit=1";
        string? firstNextPath = null;
        for (var index = 0; index < expected.Length; index++)
        {
            using var page = await GetAsync(client, nextPath, token);
            await AssertPageAsync(page, [expected[index]]);
            if (index == expected.Length - 1)
            {
                Assert.False(page.Headers.Contains("Link"));
                break;
            }

            var link = Assert.Single(page.Headers.GetValues("Link"));
            Assert.StartsWith($"<{path}?limit=1&cursor=", link);
            Assert.EndsWith(">; rel=\"next\"", link);
            nextPath = link[1..link.IndexOf('>')];
            firstNextPath ??= nextPath;
        }

        foreach (var cursorPath in new[] { Assert.IsType<string>(firstNextPath), $"{path}?limit=1&cursor={Guid.NewGuid():D}" })
        {
            using var rejected = await GetAsync(client, cursorPath, otherToken);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.True(rejected.Headers.CacheControl?.NoStore);
            Assert.Empty(await rejected.Content.ReadAsStringAsync());
            Assert.False(rejected.Headers.Contains("Link"));
        }
    }

    private static async Task AssertPageAsync(HttpResponseMessage response, Booking[] expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(expected.Select(booking => booking.Id), rows.Select(row => row.GetProperty("bookingId").GetGuid()));
        for (var i = 0; i < rows.Length; i++)
            Assert.True(expected[i].RequestedAt.EqualsExact(rows[i].GetProperty("requestedAt").GetDateTimeOffset()));
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static Booking CreateBooking(Guid customer, Guid provider, DateTimeOffset requestedAt) =>
        new()
        {
            CustomerId = customer, ProviderId = provider, CategoryId = Guid.NewGuid(),
            RequestedAt = requestedAt, ServiceName = "Synthetic booking history", ServiceAreaKey = "synthetic-area",
            Status = BookingStatus.WorkFinished, SelectedPaymentMethod = PaymentMethod.Cash,
            WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch, CashAcknowledgedAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1)
        };

    private static BookingActorMapping Mapping(string issuer, string subject, Guid id, BookingActorRole role) =>
        new() { Issuer = issuer, Subject = subject, ParticipantId = id, Role = role };

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_HISTORY_LOCALDB_HTTP_TEST") != "1")
                Skip = "Requires the verified disposable SQL Server LocalDB target and explicit opt-in.";
        }
    }
}
