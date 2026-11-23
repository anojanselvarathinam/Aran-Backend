using System.Text.Json.Serialization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingTimelineEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingTimeline(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/timeline", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces<Timeline>(200).Produces(401).Produces(404);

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

        var messages = await dbContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(message => message.BookingId == bookingId)
            .OrderBy(message => message.CreatedAtUtc)
            .ThenBy(message => message.Id)
            .Select(message => new { message.Id, message.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var events = messages.Select(message =>
            new TimelineEvent("message_sent", message.CreatedAtUtc.ToUniversalTime(), message.Id)).ToList();
        var creationIndex = events.FindIndex(entry => entry.OccurredAtUtc >= booking.CreatedAtUtc);
        events.Insert(creationIndex < 0 ? events.Count : creationIndex,
            new TimelineEvent("booking_created", booking.CreatedAtUtc.ToUniversalTime()));

        return Results.Ok(new Timeline(bookingId, events));
    }

    private sealed record Timeline(Guid BookingId, List<TimelineEvent> Events);
    private sealed record TimelineEvent(string Type, DateTimeOffset OccurredAtUtc,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MessageId = null);
}
