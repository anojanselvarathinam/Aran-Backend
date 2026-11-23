using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMessageBatchCountEndpoint
{
    private const int MaxBookingIds = 50;

    public static RouteHandlerBuilder MapNearFixBookingMessageBatchCount(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/nearfix/bookings/messages/counts", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces<BatchResponse>(200).Produces(400).Produces(401).Produces(403);

    private static async Task<IResult> ReadAsync(HttpContext context,
        [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor ||
            actor.Id == Guid.Empty || actor.Role is not (BookingActorRole.Customer or BookingActorRole.Provider))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var cancellationToken = context.RequestAborted;
        if (!context.Request.HasJsonContentType())
            return Results.BadRequest();

        BatchRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<BatchRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (request?.BookingIds is not { Length: > 0 and <= MaxBookingIds } ids ||
            ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length)
            return Results.BadRequest();

        var requested = dbContext.Bookings.AsNoTracking().Where(booking => ids.Contains(booking.Id));
        var accessible = actor.Role == BookingActorRole.Customer
            ? requested.Where(booking => booking.CustomerId == actor.Id)
            : requested.Where(booking => booking.ProviderId == actor.Id);

        var accessibleIds = accessible.Select(booking => booking.Id);
        var totals = await dbContext.Set<BookingChatMessage>()
            .Where(message => accessibleIds.Contains(message.BookingId))
            .GroupBy(message => message.BookingId)
            .Select(group => new BookingCount(group.Key, group.Count()))
            .ToDictionaryAsync(row => row.BookingId, row => row.Count, cancellationToken);

        var allowed = await accessibleIds.ToListAsync(cancellationToken);
        var allowedIds = allowed.ToHashSet();
        var counts = ids.Where(allowedIds.Contains)
            .Select(id => new BookingCount(id, totals.GetValueOrDefault(id))).ToArray();
        return Results.Ok(new BatchResponse(counts));
    }

    private sealed record BatchRequest(Guid[]? BookingIds);
    private sealed record BatchResponse(BookingCount[] Counts);
    private sealed record BookingCount(Guid BookingId, int Count);
}
