using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed class ServiceCategoryListTests
{
    [Fact]
    public async Task ReadAsync_ExcludesInactiveCategories()
    {
        await using var dbContext = CreateContext();
        var active = new ServiceCategory { Id = Guid.NewGuid(), Name = "Cleaning", IsActive = true };
        var inactive = new ServiceCategory { Id = Guid.NewGuid(), Name = "Plumbing", IsActive = false };
        dbContext.ServiceCategories.AddRange(active, inactive);
        await dbContext.SaveChangesAsync();

        var response = await ServiceCategoryList.ReadAsync(dbContext, CancellationToken.None);

        var category = Assert.Single(Assert.IsAssignableFrom<IEnumerable<ServiceCategoryListItem>>(response.Value));
        Assert.Equal(active.Id, category.Id);
    }

    [Fact]
    public async Task ReadAsync_SortsActiveCategoriesByName()
    {
        await using var dbContext = CreateContext();
        dbContext.ServiceCategories.AddRange(
            new ServiceCategory { Name = "Plumbing", IsActive = true },
            new ServiceCategory { Name = "Cleaning", IsActive = true },
            new ServiceCategory { Name = "Electrical", IsActive = true });
        await dbContext.SaveChangesAsync();

        var response = await ServiceCategoryList.ReadAsync(dbContext, CancellationToken.None);

        var categories = Assert.IsAssignableFrom<IEnumerable<ServiceCategoryListItem>>(response.Value);
        Assert.Equal(new[] { "Cleaning", "Electrical", "Plumbing" }, categories.Select(category => category.Name));
    }

    [Fact]
    public async Task ReadAsync_BreaksNameTiesByCategoryId()
    {
        await using var dbContext = CreateContext();
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        dbContext.ServiceCategories.AddRange(
            new ServiceCategory { Id = secondId, Name = "Cleaning", IsActive = true },
            new ServiceCategory { Id = firstId, Name = "Cleaning", IsActive = true });
        await dbContext.SaveChangesAsync();

        var response = await ServiceCategoryList.ReadAsync(dbContext, CancellationToken.None);

        var categories = Assert.IsAssignableFrom<IEnumerable<ServiceCategoryListItem>>(response.Value);
        Assert.Equal(new[] { firstId, secondId }, categories.Select(category => category.Id));
    }

    [Fact]
    public async Task ReadAsync_SerializesOnlyIdAndName()
    {
        await using var dbContext = CreateContext();
        var category = new ServiceCategory { Id = Guid.NewGuid(), Name = "Cleaning", IsActive = true };
        dbContext.ServiceCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var response = await ServiceCategoryList.ReadAsync(dbContext, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response.Value, JsonSerializerOptions.Web));
        var item = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(2, item.EnumerateObject().Count());
        Assert.Equal(category.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(category.Name, item.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_ReturnsAnEmptyArrayWhenNoCategoriesAreActive(bool includeInactiveCategory)
    {
        await using var dbContext = CreateContext();
        if (includeInactiveCategory)
        {
            dbContext.ServiceCategories.Add(new ServiceCategory { Name = "Cleaning", IsActive = false });
            await dbContext.SaveChangesAsync();
        }

        var response = await ServiceCategoryList.ReadAsync(dbContext, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<ServiceCategoryListItem>>(response.Value));
        Assert.Equal("[]", JsonSerializer.Serialize(response.Value, JsonSerializerOptions.Web));
    }

    private static AranDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new AranDbContext(options);
    }
}
