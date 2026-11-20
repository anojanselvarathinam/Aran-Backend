using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMessageEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingMessageSend(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/nearfix/bookings/{bookingId:guid}/messages", SendAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> SendAsync(
        Guid bookingId,
        BookingMessageRequest request,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] BookingChatService chatService,
        [FromServices] AranDbContext dbContext)
    {
        var actor = await actorResolver.ResolveAsync(httpContext);
        if (actor is not { } sender)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null)
            return Results.NotFound();

        BookingChatMessage message;
        try
        {
            message = chatService.Create(booking, sender, request.Text);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.NotFound();
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }

        dbContext.Set<BookingChatMessage>().Add(message);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Results.Json(new { messageId = message.Id, message.CreatedAtUtc },
            statusCode: StatusCodes.Status201Created);
    }

    private sealed record BookingMessageRequest(string? Text);
}
