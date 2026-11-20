using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingOnlineDemoCheckoutEndpoint
{
    public static RouteHandlerBuilder MapNearFixOnlineDemoCheckout(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/nearfix/bookings/{bookingId:guid}/online-demo-checkout", RunAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> RunAsync(
        Guid bookingId,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer } customer)
            return Results.NotFound();

        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, httpContext.RequestAborted);
        if (booking is null)
            return Results.NotFound();

        try
        {
            var result = OnlineDemoCheckout.Run(booking, customer);
            return result is null ? Results.BadRequest() : Results.Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.NotFound();
        }
        catch (InvalidOperationException)
        {
            return Results.BadRequest();
        }
    }
}
