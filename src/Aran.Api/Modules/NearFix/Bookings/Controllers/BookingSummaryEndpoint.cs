using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingSummaryEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingSummary(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        Guid bookingId,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        var actor = await actorResolver.ResolveAsync(httpContext);
        if (actor is not { } participant)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == bookingId, httpContext.RequestAborted);
        if (booking is null || !participant.IsParticipant(booking))
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        var summary = BookingProgressService.Read(booking, participant);
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(summary);
    }
}
