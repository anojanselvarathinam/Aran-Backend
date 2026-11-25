using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingStatusEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingStatus(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPatch("/api/nearfix/bookings/{bookingId:guid}/status", AdvanceAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> AdvanceAsync(
        Guid bookingId,
        BookingStatusRequest request,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        var actor = await actorResolver.ResolveAsync(httpContext);
        if (actor is not { Role: BookingActorRole.Provider } provider)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null)
            return Results.NotFound();

        try
        {
            BookingProgressService.Advance(booking, provider, request.Status ?? string.Empty);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.NotFound();
        }
        catch (InvalidOperationException)
        {
            return Results.BadRequest();
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }

        return Results.NoContent();
    }

    private sealed record BookingStatusRequest(string? Status);
}
