using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingCategoryDashboardLocalDbTests
{
    [DisposableLocalDbFact]
    public async Task Get_GroupsCategoryCountsWithinEachMappedActorScope()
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
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var first = new ServiceCategory { Id = Guid.Parse($"00000001-0000-0000-0000-{suffix}01"), Name = "Alpha", IsActive = false };
        var second = new ServiceCategory { Id = Guid.Parse($"00000000-0000-0000-0000-{suffix}02"), Name = "Alpha", IsActive = true };
        var last = new ServiceCategory { Id = Guid.NewGuid(), Name = "Zulu", IsActive = true };
        var foreign = new ServiceCategory { Id = Guid.NewGuid(), Name = "Foreign", IsActive = true };
        ServiceCategory[] categories = [last, second, first, foreign];
        var categoryIds = categories.Select(category => category.Id).ToArray();
        Booking[] bookings =
        [
            CreateBooking(customer, provider, first.Id, BookingStatus.Completed),
            CreateBooking(customer, otherProvider, second.Id, BookingStatus.Pending),
            CreateBooking(customer, otherProvider, second.Id, BookingStatus.Pending),
            CreateBooking(otherCustomer, provider, second.Id, BookingStatus.OnTheWay),
            CreateBooking(customer, provider, last.Id, BookingStatus.ProviderConfirmed),
            CreateBooking(customer, provider, last.Id, BookingStatus.WorkFinished),
            CreateBooking(otherCustomer, otherProvider, second.Id, BookingStatus.Completed),
            CreateBooking(otherCustomer, otherProvider, foreign.Id, BookingStatus.Completed),
            CreateBooking(customer, provider, Guid.NewGuid(), BookingStatus.Completed)
        ];
        var bookingIds = bookings.Select(booking => booking.Id).ToArray();

        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using (var writer = new AranDbContext(options))
            {
                await writer.Database.UseTransactionAsync(transaction);
                writer.AddRange(categories);
                writer.AddRange(bookings);
                writer.AddRange(
                    new BookingActorMapping { Issuer = issuer, Subject = "customer", ParticipantId = customer, Role = BookingActorRole.Customer },
                    new BookingActorMapping { Issuer = issuer, Subject = "provider", ParticipantId = provider, Role = BookingActorRole.Provider });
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
            app.MapNearFixBookingDashboards();
            await app.StartAsync();

            using var client = app.GetTestClient();
            var customerToken = BookingCreationLocalDbTests.CreateToken(issuer, "customer", key);
            var providerToken = BookingCreationLocalDbTests.CreateToken(issuer, "provider", key);
            const string customerPath = "/api/nearfix/bookings/dashboard/categories";
            const string providerPath = "/api/nearfix/provider/bookings/dashboard/categories";
            foreach (var (path, owner, wrongRole, secondCounts) in new[]
            {
                (customerPath, customerToken, providerToken, new long[] { 2, 0, 0, 0, 0 }),
                (providerPath, providerToken, customerToken, new long[] { 0, 0, 1, 0, 0 })
            })
            {
                using var found = await GetAsync(client, path, owner);
                Assert.Equal(HttpStatusCode.OK, found.StatusCode);
                Assert.True(found.Headers.CacheControl?.NoStore);
                using var json = JsonDocument.Parse(await found.Content.ReadAsStringAsync());
                Assert.Collection(json.RootElement.EnumerateArray(),
                    row => AssertCategory(row, first, [0, 0, 0, 0, 1]),
                    row => AssertCategory(row, second, secondCounts),
                    row => AssertCategory(row, last, [0, 1, 0, 1, 0]));

                using var missing = await GetAsync(client, path, null);
                Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
                Assert.Equal("Bearer", Assert.Single(missing.Headers.WwwAuthenticate).Scheme);
                Assert.True(missing.Headers.CacheControl?.NoStore);

                using var denied = await GetAsync(client, path, wrongRole);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.True(denied.Headers.CacheControl?.NoStore);
                Assert.Empty(await denied.Content.ReadAsStringAsync());
            }

            await using var reader = new AranDbContext(options);
            await reader.Database.UseTransactionAsync(transaction);
            var savedBookings = await reader.Bookings.AsNoTracking().Where(row => bookingIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id);
            var savedCategories = await reader.ServiceCategories.AsNoTracking().Where(row => categoryIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id);
            Assert.Equal(bookings.Length, savedBookings.Count);
            Assert.Equal(categories.Length, savedCategories.Count);
            foreach (var booking in bookings)
                AssertPersistedValues(reader, booking, savedBookings[booking.Id]);
            foreach (var category in categories)
                AssertPersistedValues(reader, category, savedCategories[category.Id]);
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.Bookings.AnyAsync(row => bookingIds.Contains(row.Id)));
            Assert.False(await reader.ServiceCategories.AnyAsync(row => categoryIds.Contains(row.Id)));
            Assert.False(await reader.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
        }
    }

    private static Booking CreateBooking(Guid customer, Guid provider, Guid category, string status) =>
        new()
        {
            CustomerId = customer, ProviderId = provider, CategoryId = category, Status = status,
            ServiceName = "Synthetic dashboard booking", ServiceAreaKey = "synthetic-private-area",
            RequestedAt = DateTimeOffset.UnixEpoch.AddDays(1)
        };

    private static void AssertPersistedValues(AranDbContext context, object original, object saved)
    {
        var before = context.Entry(original).CurrentValues;
        var after = context.Entry(saved).CurrentValues;
        foreach (var property in before.Properties)
        {
            if (before[property] is DateTimeOffset timestamp)
                Assert.True(timestamp.EqualsExact(Assert.IsType<DateTimeOffset>(after[property])));
            else
                Assert.Equal(before[property], after[property]);
        }
    }

    private static void AssertCategory(JsonElement row, ServiceCategory category, long[] expected)
    {
        string[] statuses = ["pending", "providerConfirmed", "onTheWay", "workFinished", "completed"];
        Assert.Equal(statuses.Append("categoryId").Append("categoryName").Order(StringComparer.Ordinal),
            row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(category.Id, row.GetProperty("categoryId").GetGuid());
        Assert.Equal(category.Name, row.GetProperty("categoryName").GetString());
        Assert.Equal(expected, statuses.Select(status => row.GetProperty(status).GetInt64()));
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_BOOKING_CATEGORY_DASHBOARD_LOCALDB_HTTP_TEST") != "1")
                Skip = "Requires the verified private disposable SQL Server LocalDB target and explicit opt-in.";
        }
    }
}
