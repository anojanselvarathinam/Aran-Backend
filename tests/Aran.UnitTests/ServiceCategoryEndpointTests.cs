using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Aran.UnitTests;

public sealed class ServiceCategoryEndpointTests
{
    private const string Path = "/api/nearfix/service-categories";

    [Fact]
    public async Task Get_WithoutCredentialsReturnsOnlyActiveCategoriesSortedByNameWithExactFields()
    {
        var plumbing = new ServiceCategory { Id = Guid.NewGuid(), Name = "Plumbing", IsActive = true };
        var cleaning = new ServiceCategory { Id = Guid.NewGuid(), Name = "Cleaning", IsActive = true };
        var inactive = new ServiceCategory { Id = Guid.NewGuid(), Name = "Electrical", IsActive = false };
        using var factory = CreateFactory();
        await SeedAsync(factory, plumbing, inactive, cleaning);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Collection(json.RootElement.EnumerateArray(),
            item => AssertCategory(item, cleaning),
            item => AssertCategory(item, plumbing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_ReturnsOkWithEmptyArrayWhenNoCategoriesAreActive(bool hasInactiveCategory)
    {
        ServiceCategory[] categories = hasInactiveCategory
            ? [new ServiceCategory { Name = "Inactive", IsActive = false }]
            : [];
        using var factory = CreateFactory();
        await SeedAsync(factory, categories);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    private static void AssertCategory(JsonElement item, ServiceCategory expected)
    {
        Assert.Equal(new[] { "id", "name" }, item.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expected.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(expected.Name, item.GetProperty("name").GetString());
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var databaseName = Guid.NewGuid().ToString();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("NearFix:BookingSummary:Enabled", "false");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<PostgreSqlAranDbContext>>();
                services.RemoveAll<DbContextOptions<PostgreSqlAranDbContext>>();
                services.AddDbContext<AranDbContext, PostgreSqlAranDbContext>(options => options.UseInMemoryDatabase(databaseName));
            });
            OfflinePostgreSqlTestConfiguration.Configure(builder);
        });
    }

    private static async Task SeedAsync(WebApplicationFactory<Program> factory, params ServiceCategory[] categories)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        dbContext.ServiceCategories.AddRange(categories);
        await dbContext.SaveChangesAsync();
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
}
