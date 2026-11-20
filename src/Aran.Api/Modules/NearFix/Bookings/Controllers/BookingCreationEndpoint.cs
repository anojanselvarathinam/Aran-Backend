using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal interface IBookingProviderProfileLookup
{
    /// <summary>Loads the provider's offerings and coverage from trusted backend data.</summary>
    Task<ProviderProfileInput?> FindAsync(Guid providerId, CancellationToken cancellationToken);
}

internal static class BookingCreationEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingCreation(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/nearfix/bookings", CreateAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> CreateAsync(
        CreateBookingRequest request,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] IBookingProviderProfileLookup providerLookup,
        [FromServices] BookingService bookingService,
        [FromServices] AranDbContext dbContext)
    {
        var actor = await actorResolver.ResolveAsync(httpContext);
        if (actor is not { Role: BookingActorRole.Customer } customer)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var cancellationToken = httpContext.RequestAborted;
        var profile = request.ProviderId is Guid providerId && providerId != Guid.Empty
            ? await providerLookup.FindAsync(providerId, cancellationToken)
            : null;

        Booking booking;
        try
        {
            booking = bookingService.CreatePendingBooking(customer.Id, request, profile);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest();
        }

        dbContext.Bookings.Add(booking);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Results.Json(new { bookingId = booking.Id, booking.Status },
            statusCode: StatusCodes.Status201Created);
    }
}
