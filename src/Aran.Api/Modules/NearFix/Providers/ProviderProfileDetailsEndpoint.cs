using System.Text.Json.Serialization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

internal interface IProviderProfileDetailsSource
{
    /// <summary>Resolves an exact public reference to an active profile, or returns null.</summary>
    Task<ProviderProfileInput?> FindActiveAsync(string providerRef, CancellationToken cancellationToken);
}

internal static class ProviderProfileDetailsEndpoint
{
    public static RouteHandlerBuilder MapNearFixProviderProfileDetails(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/providers/{providerRef}", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        string providerRef,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext,
        [FromServices] IProviderProfileDetailsSource source)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var categoryValues = httpContext.Request.Query["categoryId"];
        var areaValues = httpContext.Request.Query["serviceAreaKey"];
        if (categoryValues.Count != 1 || !Guid.TryParse(categoryValues[0], out var categoryId) ||
            categoryId == Guid.Empty || areaValues.Count != 1 || string.IsNullOrWhiteSpace(areaValues[0]))
            return Results.BadRequest();

        var cancellationToken = httpContext.RequestAborted;
        if (!await dbContext.ServiceCategories.AnyAsync(
            category => category.Id == categoryId && category.IsActive, cancellationToken))
            return Results.NotFound();

        var input = await source.FindActiveAsync(providerRef, cancellationToken);
        if (input is null)
            return Results.NotFound();

        var profile = ProviderProfileLookup.Find(input.Candidate.ProviderId, categoryId,
            new ResolvedServiceArea(areaValues[0]!), input);
        return profile is null
            ? Results.NotFound()
            : Results.Ok(new ProviderProfileDetails(providerRef, profile.DisplayName,
                profile.OfferedServices, profile.Rating, profile.YearsOfExperience));
    }

    private sealed record ProviderProfileDetails(
        string ProviderRef,
        string DisplayName,
        IReadOnlyList<string> ServiceLabels,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? Rating,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExperienceYears);
}
