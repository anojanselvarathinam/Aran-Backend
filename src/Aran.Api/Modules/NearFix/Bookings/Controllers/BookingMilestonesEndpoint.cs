using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMilestonesEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingMilestones(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/milestones", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces<BookingMilestones>(200).Produces(401).Produces(404);

    private static async Task<IResult> ReadAsync(Guid bookingId, HttpContext context,
        [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor || actor.Id == Guid.Empty)
            return Results.NotFound();

        var query = dbContext.Bookings.AsNoTracking().Where(booking => booking.Id == bookingId);
        switch (actor.Role)
        {
            case BookingActorRole.Customer:
                query = query.Where(booking => booking.CustomerId == actor.Id);
                break;
            case BookingActorRole.Provider:
                query = query.Where(booking => booking.ProviderId == actor.Id);
                break;
            default:
                return Results.NotFound();
        }

        var milestones = await query.Select(booking => new
        {
            booking.WorkConfirmedAtUtc,
            booking.CompletedAtUtc
        }).SingleOrDefaultAsync(context.RequestAborted);

        return milestones is null
            ? Results.NotFound()
            : Results.Ok(new BookingMilestones(bookingId,
                milestones.WorkConfirmedAtUtc?.ToUniversalTime(), milestones.CompletedAtUtc?.ToUniversalTime()));
    }

    private sealed record BookingMilestones(Guid BookingId, DateTimeOffset? WorkConfirmedAtUtc, DateTimeOffset? CompletedAtUtc);
}
