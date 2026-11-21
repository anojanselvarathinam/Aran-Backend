using Aran.Api.Infrastructure.Persistence;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public sealed record ServiceCategoryListItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name);

internal static class ServiceCategoryList
{
    public static async Task<OkObjectResult> ReadAsync(
        AranDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var items = await ServiceCategoryQueries.Active(dbContext)
            .OrderBy(category => category.Name)
            .ThenBy(category => category.Id)
            .Select(category => new ServiceCategoryListItem(category.Id, category.Name))
            .ToListAsync(cancellationToken);

        return new OkObjectResult(items);
    }
}
