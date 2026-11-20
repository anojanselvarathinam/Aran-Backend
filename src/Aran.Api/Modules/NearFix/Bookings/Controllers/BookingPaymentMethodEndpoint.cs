using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingPaymentMethodEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingPaymentMethod(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPut("/api/nearfix/bookings/{bookingId:guid}/payment-method", SelectAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> SelectAsync(
        Guid bookingId,
        PaymentMethodRequest request,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer } customer)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null)
            return Results.NotFound();

        PaymentMethod? method = request.Method switch
        {
            nameof(PaymentMethod.Cash) => PaymentMethod.Cash,
            nameof(PaymentMethod.OnlineDemo) => PaymentMethod.OnlineDemo,
            _ => null
        };
        try
        {
            PaymentMethodSelection.Select(booking, customer, method);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.NotFound();
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or InvalidOperationException)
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

    private sealed record PaymentMethodRequest(string? Method);
}
