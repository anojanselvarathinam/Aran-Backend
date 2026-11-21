using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

internal sealed record ProviderDiscoveryCandidate(
    ProviderCandidate Eligibility,
    string ProviderRef,
    string DisplayName);

internal interface IProviderDiscoverySource
{
    /// <summary>Returns trusted discovery data with one public reference per provider.</summary>
    Task<IReadOnlyList<ProviderDiscoveryCandidate>> FindAsync(
        Guid categoryId, ResolvedServiceArea area, CancellationToken cancellationToken);
}

internal static class ProviderDiscoveryEndpoint
{
    public static RouteHandlerBuilder MapNearFixProviderDiscovery(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/providers", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext,
        [FromServices] IProviderDiscoverySource source)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var query = httpContext.Request.Query;
        var categoryValues = query["categoryId"];
        var areaValues = query["serviceAreaKey"];
        var modeValues = query["mode"];
        if (categoryValues.Count != 1 || !Guid.TryParse(categoryValues[0], out var categoryId) ||
            categoryId == Guid.Empty || areaValues.Count != 1 || string.IsNullOrWhiteSpace(areaValues[0]) ||
            modeValues.Count > 1)
            return Results.BadRequest();

        ProviderListMode? mode = (modeValues.Count == 0 ? "all" : modeValues[0]) switch
        {
            "all" => ProviderListMode.All,
            "within5km" => ProviderListMode.Within5Km,
            "topRated" => ProviderListMode.TopRated,
            _ => null
        };
        if (mode is null)
            return Results.BadRequest();

        var cancellationToken = httpContext.RequestAborted;
        if (!await dbContext.ServiceCategories.AnyAsync(
            category => category.Id == categoryId && category.IsActive, cancellationToken))
            return Results.Ok(Array.Empty<ProviderDiscoveryItem>());

        var area = new ResolvedServiceArea(areaValues[0]!);
        var candidates = await source.FindAsync(categoryId, area, cancellationToken);
        var byId = candidates.ToDictionary(candidate => candidate.Eligibility.ProviderId);
        var eligible = ProviderList.Create(categoryId, area, candidates.Select(candidate => candidate.Eligibility), mode.Value);
        var results = eligible.Select(item => new ProviderDiscoveryItem(
            byId[item.ProviderId].ProviderRef,
            byId[item.ProviderId].DisplayName,
            item.Rating)).ToArray();

        return Results.Ok(results);
    }

    private sealed record ProviderDiscoveryItem(string ProviderRef, string DisplayName, decimal? Rating);
}
