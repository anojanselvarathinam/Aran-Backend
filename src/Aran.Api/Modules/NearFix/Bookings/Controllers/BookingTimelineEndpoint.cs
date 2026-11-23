using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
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
            .Produces<Timeline>(200).Produces(400).Produces(401).Produces(404);

    private static async Task<IResult> ReadAsync(Guid bookingId, HttpContext context,
        [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext,
        [FromServices] IDataProtectionProvider dataProtection)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor)
            return Results.NotFound();

        var cancellationToken = context.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null || !actor.IsParticipant(booking))
            return Results.NotFound();

        var parameters = context.Request.Query;
        int? limit = null;
        if (parameters.TryGetValue("limit", out var limits))
        {
            if (limits.Count != 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || size is < 1 or > 100)
                return Results.BadRequest();

            limit = size;
        }

        var creation = new TimelineEvent("booking_created", booking.CreatedAtUtc.ToUniversalTime());
        var includeCreation = true;
        var query = dbContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(message => message.BookingId == bookingId);
        var protector = limit is int pageSize
            ? dataProtection.CreateProtector("NearFix.BookingTimeline.Cursor.v1", bookingId.ToString("D"),
                actor.Id.ToString("D"), actor.Role.ToString(), pageSize.ToString(CultureInfo.InvariantCulture))
            : null;
        if (parameters.TryGetValue("cursor", out var cursors))
        {
            if (protector is null || cursors.Count != 1 ||
                !TryReadCursor(protector, cursors[0], out var timestamp, out var messageId))
                return Results.BadRequest();

            if (messageId is { } id)
            {
                includeCreation = timestamp < creation.OccurredAtUtc;
                query = query.Where(message => message.CreatedAtUtc > timestamp ||
                    (message.CreatedAtUtc >= timestamp && message.Id.CompareTo(id) > 0));
            }
            else
            {
                if (timestamp != creation.OccurredAtUtc)
                    return Results.BadRequest();

                includeCreation = false;
                query = query.Where(message => message.CreatedAtUtc >= timestamp);
            }
        }

        var ordered = query.OrderBy(message => message.CreatedAtUtc)
            .ThenBy(message => message.Id)
            .Select(message => new { message.Id, message.CreatedAtUtc });
        var messages = await (limit is int sizeLimit ? ordered.Take(sizeLimit + 1) : ordered)
            .ToListAsync(cancellationToken);

        var events = messages.Select(message =>
            new TimelineEvent("message_sent", message.CreatedAtUtc.ToUniversalTime(), message.Id)).ToList();
        if (includeCreation)
        {
            var creationIndex = events.FindIndex(entry => entry.OccurredAtUtc >= creation.OccurredAtUtc);
            events.Insert(creationIndex < 0 ? events.Count : creationIndex, creation);
        }

        if (limit is int count && events.Count > count)
        {
            events.RemoveRange(count, events.Count - count);
            var next = QueryHelpers.AddQueryString($"/api/nearfix/bookings/{bookingId:D}/timeline",
                new Dictionary<string, string?>
                {
                    ["limit"] = count.ToString(CultureInfo.InvariantCulture),
                    ["cursor"] = WriteCursor(protector!, events[^1])
                });
            context.Response.Headers.Link = $"<{next}>; rel=\"next\"";
        }

        return Results.Ok(new Timeline(bookingId, events));
    }

    // A timestamp alone denotes creation. A timestamp followed by a GUID denotes a message.
    private static string WriteCursor(IDataProtector protector, TimelineEvent last)
    {
        var payload = new byte[last.MessageId.HasValue ? sizeof(long) + 16 : sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(payload, last.OccurredAtUtc.UtcTicks);
        if (last.MessageId is { } id)
            id.TryWriteBytes(payload.AsSpan(sizeof(long)));
        return WebEncoders.Base64UrlEncode(protector.Protect(payload));
    }

    private static bool TryReadCursor(IDataProtector protector, string? cursor, out DateTimeOffset timestamp, out Guid? id)
    {
        timestamp = default;
        id = null;
        if (string.IsNullOrEmpty(cursor) || cursor.Length > 512)
            return false;

        byte[] payload;
        try
        {
            var encoded = WebEncoders.Base64UrlDecode(cursor);
            if (WebEncoders.Base64UrlEncode(encoded) != cursor)
                return false;
            payload = protector.Unprotect(encoded);
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return false;
        }

        if (payload.Length is not (sizeof(long) or sizeof(long) + 16))
            return false;

        var ticks = BinaryPrimitives.ReadInt64BigEndian(payload);
        if (ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks)
            return false;

        timestamp = new DateTimeOffset(ticks, TimeSpan.Zero);
        if (payload.Length > sizeof(long))
            id = new Guid(payload.AsSpan(sizeof(long)));
        return true;
    }

    private sealed record Timeline(Guid BookingId, List<TimelineEvent> Events);
    private sealed record TimelineEvent(string Type, DateTimeOffset OccurredAtUtc,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MessageId = null);
}
