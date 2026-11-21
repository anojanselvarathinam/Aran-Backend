using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Quotations;

internal sealed record ServiceEstimateInput(ProviderProfileInput Profile, ServiceEstimatePrices? Prices);

internal interface IServiceEstimateSource
{
    /// <summary>Resolves an exact public reference to an active profile and trusted pricing for the selection.</summary>
    Task<ServiceEstimateInput?> FindAsync(
        string providerRef, Guid categoryId, ResolvedServiceArea area, string serviceLabel,
        CancellationToken cancellationToken);
}

internal static class ServiceEstimateEndpoint
{
    public static RouteHandlerBuilder MapNearFixServiceEstimate(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/providers/{providerRef}/estimate", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        string providerRef,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext,
        [FromServices] IServiceEstimateSource source)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var query = httpContext.Request.Query;
        var categories = query["categoryId"];
        var areas = query["serviceAreaKey"];
        var services = query["serviceLabel"];
        if (categories.Count != 1 || !Guid.TryParse(categories[0], out var categoryId) || categoryId == Guid.Empty ||
            areas.Count != 1 || string.IsNullOrWhiteSpace(areas[0]) ||
            services.Count != 1 || string.IsNullOrWhiteSpace(services[0]))
            return Results.BadRequest();

        var cancellationToken = httpContext.RequestAborted;
        if (!await dbContext.ServiceCategories.AnyAsync(
            category => category.Id == categoryId && category.IsActive, cancellationToken))
            return Results.NotFound();

        var area = new ResolvedServiceArea(areas[0]!);
        var serviceLabel = services[0]!;
        var input = await source.FindAsync(providerRef, categoryId, area, serviceLabel, cancellationToken);
        if (input is null)
            return Results.NotFound();

        var result = ServiceEstimateCalculator.Calculate(input.Profile.Candidate.ProviderId,
            categoryId, area, serviceLabel, input.Profile, input.Prices);

        if (result.Estimate is { } estimate)
            return Results.Ok(new { status = "NonbindingEstimate", estimate.Currency, estimate.Labor,
                estimate.InspectionFee, estimate.MaterialsOrParts, estimate.Total });

        return result.Status == ServiceEstimateStatus.PricingUnavailable
            ? Results.Ok(new { status = "PricingUnavailable", currency = "LKR" })
            : Results.NotFound();
    }
}
