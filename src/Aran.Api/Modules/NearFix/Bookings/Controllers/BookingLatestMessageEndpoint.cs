using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingLatestMessageEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingLatestMessage(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/messages/latest", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces<LatestMessage>(200).Produces(204).Produces(401).Produces(404);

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

        var latest = await dbContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(message => message.BookingId == bookingId)
            .OrderByDescending(message => message.CreatedAtUtc)
            .ThenByDescending(message => message.Id)
            .Select(message => new { message.Id, message.CreatedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);

        return latest is null
            ? Results.NoContent()
            : Results.Ok(new LatestMessage(latest.Id, latest.CreatedAtUtc.ToUniversalTime()));
    }

    private sealed record LatestMessage(Guid MessageId, DateTimeOffset CreatedAtUtc);
}
