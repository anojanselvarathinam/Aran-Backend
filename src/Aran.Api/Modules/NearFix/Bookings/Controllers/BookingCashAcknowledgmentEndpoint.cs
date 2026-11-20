using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingCashAcknowledgmentEndpoint
{
    public static RouteHandlerBuilder MapNearFixCashAcknowledgment(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPut("/api/nearfix/bookings/{bookingId:guid}/cash-acknowledgment", AcknowledgeAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> AcknowledgeAsync(
        Guid bookingId,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] BookingConfirmationService confirmations,
        [FromServices] AranDbContext dbContext)
    {
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Provider } provider)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null)
            return Results.NotFound();

        // Recheck eligibility against the winning state if another request saves first.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var alreadyConfirmed = booking.CashAcknowledgedAtUtc.HasValue;
            try
            {
                confirmations.AcknowledgeCash(booking, provider);
            }
            catch (UnauthorizedAccessException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest();
            }

            if (alreadyConfirmed)
                return Results.NoContent();

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                return Results.NoContent();
            }
            catch (DbUpdateConcurrencyException)
            {
                var entry = dbContext.Entry(booking);
                await entry.ReloadAsync(cancellationToken);
                if (entry.State == EntityState.Detached)
                    return Results.NotFound();
            }
        }

        return Results.Conflict();
    }
}
