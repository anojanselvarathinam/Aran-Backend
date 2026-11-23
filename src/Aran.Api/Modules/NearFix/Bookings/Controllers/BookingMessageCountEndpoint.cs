using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMessageCountEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingMessageCount(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/messages/count", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces<MessageCount>(200).Produces(401).Produces(404);

    private static async Task<IResult> ReadAsync(Guid bookingId, HttpContext context,
        [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor)
            return Results.NotFound();

        var cancellationToken = context.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null || !actor.IsParticipant(booking))
            return Results.NotFound();

        var count = await dbContext.Set<BookingChatMessage>()
            .CountAsync(message => message.BookingId == bookingId, cancellationToken);
        return Results.Ok(new MessageCount(count));
    }

    private sealed record MessageCount(int Count);
}
