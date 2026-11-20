using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMessageHistoryEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingMessageHistory(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/messages", ReadAsync)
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
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null || !participant.IsParticipant(booking))
            return Results.NotFound();

        var messages = await dbContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(message => message.BookingId == bookingId)
            .OrderBy(message => message.CreatedAtUtc)
            .ThenBy(message => message.Id)
            .Select(message => new { message.Id, message.SenderId, message.Text, message.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        return Results.Ok(messages.Select(message => new
        {
            messageId = message.Id,
            senderRole = GetSenderRole(message.SenderId, booking.CustomerId, booking.ProviderId),
            message.Text,
            createdAtUtc = message.CreatedAtUtc.ToUniversalTime()
        }));
    }

    // A stored sender ID can identify a role only when it matches exactly one participant.
    private static string? GetSenderRole(Guid senderId, Guid customerId, Guid providerId) =>
        (senderId == customerId, senderId == providerId) switch
        {
            (true, false) => "customer",
            (false, true) => "provider",
            _ => null
        };
}
