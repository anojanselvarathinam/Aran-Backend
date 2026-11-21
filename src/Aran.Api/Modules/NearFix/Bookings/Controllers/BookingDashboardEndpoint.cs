using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingDashboardEndpoint
{
    public static void MapNearFixBookingDashboards(this IEndpointRouteBuilder endpoints)
    {
        MapDashboard(endpoints, "/api/nearfix/bookings/dashboard", BookingActorRole.Customer);
        MapDashboard(endpoints, "/api/nearfix/provider/bookings/dashboard", BookingActorRole.Provider);
    }

    private static void MapDashboard(IEndpointRouteBuilder endpoints, string path, BookingActorRole role) =>
        endpoints.MapGet(path, (HttpContext context, [FromServices] JwtBookingActorResolver actorResolver,
            [FromServices] AranDbContext dbContext) => ReadAsync(role, context, actorResolver, dbContext))
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        BookingActorRole role, HttpContext context, JwtBookingActorResolver actorResolver, AranDbContext dbContext)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor || actor.Role != role)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var bookings = dbContext.Bookings.AsNoTracking();
        var scoped = role == BookingActorRole.Customer
            ? bookings.Where(booking => booking.CustomerId == actor.Id)
            : bookings.Where(booking => booking.ProviderId == actor.Id);
        var counts = await scoped.GroupBy(booking => booking.Status)
            .Select(group => new { Status = group.Key, Count = group.LongCount() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, context.RequestAborted);

        return Results.Ok(new
        {
            pending = counts.GetValueOrDefault(BookingStatus.Pending),
            providerConfirmed = counts.GetValueOrDefault(BookingStatus.ProviderConfirmed),
            onTheWay = counts.GetValueOrDefault(BookingStatus.OnTheWay),
            workFinished = counts.GetValueOrDefault(BookingStatus.WorkFinished),
            completed = counts.GetValueOrDefault(BookingStatus.Completed)
        });
    }
}
