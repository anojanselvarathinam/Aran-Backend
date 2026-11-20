using System.Data;
using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed class ServiceCategoryLocalDbTests
{
    private const string Route = "/api/nearfix/service-categories";

    [DisposableLocalDbFact]
    public async Task Get_FiltersAndProjectsSqlServerCategoriesAndReturnsEmptyWhenNoneAreActive()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var plumbing = new ServiceCategory { Id = Guid.NewGuid(), Name = "Plumbing fixture", IsActive = true };
        var cleaning = new ServiceCategory { Id = Guid.NewGuid(), Name = "Cleaning fixture", IsActive = true };
        var inactive = new ServiceCategory { Id = Guid.NewGuid(), Name = "Electrical fixture", IsActive = false };
        Guid[] fixtureIds = [plumbing.Id, cleaning.Id, inactive.Id];

        // Hold the no-active-categories condition for the life of the test without editing existing rows.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            await using var writer = new AranDbContext(options);
            await writer.Database.UseTransactionAsync(transaction);
            Assert.False(await writer.ServiceCategories.AnyAsync(category => category.IsActive),
                "Fixture isolation requires the disposable database to have no existing active categories.");

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Services.AddScoped(_ =>
            {
                var context = new AranDbContext(options);
                context.Database.UseTransaction(transaction);
                return context;
            });

            await using var app = builder.Build();
            app.MapNearFixServiceCategories();
            await app.StartAsync();
            using var client = app.GetTestClient();

            writer.ServiceCategories.AddRange(plumbing, inactive, cleaning);
            await writer.SaveChangesAsync();

            using (var response = await client.GetAsync(Route))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Collection(json.RootElement.EnumerateArray(),
                    category => AssertCategory(category, cleaning),
                    category => AssertCategory(category, plumbing));
            }

            plumbing.IsActive = false;
            cleaning.IsActive = false;
            await writer.SaveChangesAsync();

            using var empty = await client.GetAsync(Route);
            Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
            Assert.Equal("[]", await empty.Content.ReadAsStringAsync());
        }
        finally
        {
            await transaction.RollbackAsync();
            await using var reader = new AranDbContext(options);
            Assert.False(await reader.ServiceCategories.AnyAsync(category => fixtureIds.Contains(category.Id)));
        }
    }

    private static void AssertCategory(JsonElement item, ServiceCategory expected)
    {
        Assert.Equal(new[] { "id", "name" }, item.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expected.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(expected.Name, item.GetProperty("name").GetString());
    }

    private sealed class DisposableLocalDbFactAttribute : FactAttribute
    {
        public DisposableLocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ARAN_RUN_CATEGORY_LOCALDB_HTTP_TEST") != "1")
                Skip = "Opt in only after verifying the designated private disposable LocalDB database has no active categories.";
        }
    }
}
