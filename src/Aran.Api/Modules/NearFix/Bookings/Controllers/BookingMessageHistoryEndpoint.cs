using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingMessageHistoryEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingMessageHistory(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/messages", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        Guid bookingId,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext,
        [FromServices] IDataProtectionProvider dataProtection)
    {
        var actor = await actorResolver.ResolveAsync(httpContext);
        if (actor is not { } participant)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null || !participant.IsParticipant(booking))
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        var parameters = httpContext.Request.Query;
        int? limit = null;
        if (parameters.TryGetValue("limit", out var limits))
        {
            if (limits.Count != 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || size is < 1 or > 100)
            {
                httpContext.Response.Headers.CacheControl = "no-store";
                return Results.BadRequest();
            }

            limit = size;
        }

        var cursorProtector = dataProtection.CreateProtector("NearFix.BookingMessageHistory.Cursor.v1",
            bookingId.ToString("D"), participant.Id.ToString("D"), participant.Role.ToString());
        var query = dbContext.Set<BookingChatMessage>().AsNoTracking()
            .Where(message => message.BookingId == bookingId);
        if (parameters.TryGetValue("cursor", out var cursors))
        {
            if (limit is null || cursors.Count != 1
                || !TryReadCursor(cursorProtector, cursors[0], out var createdAt, out var messageId))
            {
                httpContext.Response.Headers.CacheControl = "no-store";
                return Results.BadRequest();
            }

            query = query.Where(message => message.CreatedAtUtc > createdAt
                || (message.CreatedAtUtc >= createdAt && message.Id.CompareTo(messageId) > 0));
        }

        var ordered = query.OrderBy(message => message.CreatedAtUtc)
            .ThenBy(message => message.Id)
            .Select(message => new { message.Id, message.SenderId, message.Text, message.CreatedAtUtc });
        var messages = await (limit is int pageSize ? ordered.Take(pageSize + 1) : ordered)
            .ToListAsync(cancellationToken);

        if (limit is int requestedSize && messages.Count > requestedSize)
        {
            messages.RemoveAt(requestedSize);
            var last = messages[^1];
            var next = QueryHelpers.AddQueryString($"/api/nearfix/bookings/{bookingId:D}/messages",
                new Dictionary<string, string?>
                {
                    ["limit"] = requestedSize.ToString(CultureInfo.InvariantCulture),
                    ["cursor"] = WriteCursor(cursorProtector, last.CreatedAtUtc, last.Id)
                });
            httpContext.Response.Headers.Link = $"<{next}>; rel=\"next\"";
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(messages.Select(message => new
        {
            messageId = message.Id,
            senderRole = GetSenderRole(message.SenderId, booking.CustomerId, booking.ProviderId),
            message.Text,
            createdAtUtc = message.CreatedAtUtc.ToUniversalTime()
        }));
    }

    private const int CursorPayloadLength = sizeof(long) + 16;

    private static string WriteCursor(IDataProtector protector, DateTimeOffset createdAt, Guid messageId)
    {
        var payload = new byte[CursorPayloadLength];
        BinaryPrimitives.WriteInt64BigEndian(payload, createdAt.UtcTicks);
        messageId.TryWriteBytes(payload.AsSpan(sizeof(long)));
        return WebEncoders.Base64UrlEncode(protector.Protect(payload));
    }

    private static bool TryReadCursor(IDataProtector protector, string? cursor,
        out DateTimeOffset createdAt, out Guid messageId)
    {
        createdAt = default;
        messageId = default;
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

        if (payload.Length != CursorPayloadLength)
            return false;

        var ticks = BinaryPrimitives.ReadInt64BigEndian(payload);
        if (ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks)
            return false;

        createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        messageId = new Guid(payload.AsSpan(sizeof(long)));
        return true;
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
