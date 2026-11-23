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
using Xunit.Abstractions;

namespace Aran.UnitTests;

public sealed class BookingHistoryLocalDbTests(ITestOutputHelper output)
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
        // Use one participant ID in both roles so cross-role cursor rejection cannot rely on the anchor being absent.
        var provider = customer;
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
        first.CreatedAtUtc = instant;
        second.CreatedAtUtc = instant.AddHours(-1).ToOffset(TimeSpan.FromHours(5.5));
        older.CreatedAtUtc = second.CreatedAtUtc.AddTicks(-1);
        customerOnly.CreatedAtUtc = providerOnly.CreatedAtUtc = instant.AddTicks(1);
        var pending = CreateBooking(customer, provider, instant.AddMinutes(-2));
        pending.Status = BookingStatus.Pending;
        pending.CreatedAtUtc = instant;
        Booking[] fixtures = [second, older, providerOnly, first, customerOnly, pending];
        foreach (var booking in fixtures)
            booking.CategoryId = first.CategoryId;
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

            bool matchesUppercase;
            await using (var probe = new AranDbContext(options))
            {
                await probe.Database.UseTransactionAsync(transaction);
                var collation = await probe.Database.SqlQueryRaw<string>("""
                    SELECT collation_name AS [Value] FROM sys.columns
                    WHERE object_id = OBJECT_ID(N'dbo.Bookings') AND name = N'ServiceName'
                    """).SingleAsync();
                matchesUppercase = await probe.Database.SqlQuery<bool>($"""
                    SELECT CAST(CASE WHEN CHARINDEX(N'HISTORY', [ServiceName]) > 0 THEN 1 ELSE 0 END AS bit) AS [Value]
                    FROM [dbo].[Bookings] WHERE [Id] = {first.Id}
                    """).SingleAsync();
                output.WriteLine($"ServiceName collation: {collation}. Uppercase HISTORY matches lowercase history: {matchesUppercase}.");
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
            const string customerPath = "/api/nearfix/bookings";
            const string providerPath = "/api/nearfix/provider/bookings";
            var customerToken = BookingCreationLocalDbTests.CreateToken(issuer, "customer", key);
            var providerToken = BookingCreationLocalDbTests.CreateToken(issuer, "provider", key);
            var otherCustomerToken = BookingCreationLocalDbTests.CreateToken(issuer, "other-customer", key);
            var otherProviderToken = BookingCreationLocalDbTests.CreateToken(issuer, "other-provider", key);
            await AssertHistoryAsync(client, customerPath, customerToken, otherCustomerToken,
                [customerOnly, first, second, older, pending], providerOnly);
            await AssertHistoryAsync(client, providerPath, providerToken, otherProviderToken,
                [providerOnly, first, second, older, pending], customerOnly);
            await AssertDateRangeAsync(client, customerPath, providerPath, customerToken, providerToken,
                otherCustomerToken, first, second, providerOnly, matchesUppercase);
            await AssertDateRangeAsync(client, providerPath, customerPath, providerToken, customerToken,
                otherProviderToken, first, second, customerOnly, matchesUppercase);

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

    private static async Task AssertDateRangeAsync(HttpClient client, string path, string oppositePath,
        string token, string oppositeToken, string otherActorToken, Booking first, Booking second, Booking foreign,
        bool matchesUppercase)
    {
        var category = $"&categoryId={first.CategoryId:D}";
        var filters = "&status=work_finished&fromUtc=2030-01-02T14:30:00%2B05:30&toUtc=2030-01-02T05:00:00-05:00"
            + category;
        using var exact = await GetAsync(client, $"{path}?search=%20{second.Id:D}%20{filters}", token);
        await AssertPageAsync(exact, [second]);
        foreach (var id in new[] { foreign.Id, Guid.NewGuid() })
        {
            using var missing = await GetAsync(client, $"{path}?search={id:D}", token);
            await AssertPageAsync(missing, []);
        }
        using var wrongCategory = await GetAsync(client, $"{path}?search={second.Id:D}&categoryId={Guid.NewGuid():D}", token);
        await AssertPageAsync(wrongCategory, []);

        using var uppercase = await GetAsync(client, path + "?search=HISTORY" + filters, token);
        await AssertPageAsync(uppercase, matchesUppercase ? [first, second] : []);
        foreach (var invalid in new[] { "", "%20", "history&search=history", new string('x', 101) })
        {
            using var rejected = await GetAsync(client, $"{path}?search={invalid}", token);
            await AssertRejectedSearchAsync(rejected);
        }

        filters += "&search=%20history%20";
        const string from = "fromUtc=2030-01-02T09%3A00%3A00.0000000Z";
        const string to = "toUtc=2030-01-02T10%3A00%3A00.0000000Z";
        using var full = await GetAsync(client, path + "?limit=100" + filters, token);
        await AssertPageAsync(full, [first, second]);
        Assert.False(full.Headers.Contains("Link"));

        using var page = await GetAsync(client, path + "?limit=1" + filters, token);
        await AssertPageAsync(page, [first]);
        var link = Assert.Single(page.Headers.GetValues("Link"));
        Assert.StartsWith($"<{path}?limit=1&cursor=", link);
        Assert.EndsWith(">; rel=\"next\"", link);
        Assert.Contains("&status=work_finished", link);
        Assert.Contains(from, link);
        Assert.Contains(to, link);
        Assert.Contains(category, link);
        Assert.Contains("&search=history", link);
        var next = link[1..link.IndexOf('>')];

        using var continuation = await GetAsync(client, next, token);
        await AssertPageAsync(continuation, [second]);
        Assert.False(continuation.Headers.Contains("Link"));

        (string Path, string Token)[] mismatches =
        [
            (next, otherActorToken),
            (next.Replace("&search=history", "&search=story", StringComparison.Ordinal), token),
            (next.Replace("&search=history", "", StringComparison.Ordinal), token),
            (next.Replace(category, "", StringComparison.Ordinal), token),
            (oppositePath + next[path.Length..], oppositeToken),
            (next.Replace("&status=work_finished", "", StringComparison.Ordinal), token),
            (next.Replace(from, "fromUtc=2030-01-02T08%3A00%3A00Z", StringComparison.Ordinal), token),
            (next.Replace(to, "toUtc=2030-01-02T11%3A00%3A00Z", StringComparison.Ordinal), token)
        ];
        foreach (var (url, credential) in mismatches)
        {
            using var rejected = await GetAsync(client, url, credential);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.True(rejected.Headers.CacheControl?.NoStore);
            Assert.Empty(await rejected.Content.ReadAsStringAsync());
            Assert.False(rejected.Headers.Contains("Link"));
        }

        using var denied = await GetAsync(client, next, oppositeToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True(denied.Headers.CacheControl?.NoStore);
        Assert.Empty(await denied.Content.ReadAsStringAsync());
    }

    private static async Task AssertRejectedSearchAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Link"));
    }

    private static async Task AssertPageAsync(HttpResponseMessage response, Booking[] expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(expected.Select(booking => booking.Id), rows.Select(row => row.GetProperty("bookingId").GetGuid()));
        for (var i = 0; i < rows.Length; i++)
        {
            Assert.Equal(new[] { "bookingId", "requestedAt", "serviceName", "status" },
                rows[i].EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.True(expected[i].RequestedAt.EqualsExact(rows[i].GetProperty("requestedAt").GetDateTimeOffset()));
        }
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
