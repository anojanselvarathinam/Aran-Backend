using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

internal static class ServiceCategoryEndpoint
{
    public static RouteHandlerBuilder MapNearFixServiceCategories(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/service-categories", ReadAsync)
            .AllowAnonymous();

    private static async Task<IResult> ReadAsync(
        [FromServices] AranDbContext dbContext, CancellationToken cancellationToken)
    {
        var response = await ServiceCategoryList.ReadAsync(dbContext, cancellationToken);
        return Results.Ok(response.Value);
    }
}
