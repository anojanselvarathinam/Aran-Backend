using System.Globalization;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingHistoryEndpoint
{
    private const string CustomerPath = "/api/nearfix/bookings";
    private const string ProviderPath = "/api/nearfix/provider/bookings";
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;
    private const int MaxSearchLength = 100;
    private static readonly string[] TimestampFormats =
        ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    public static RouteHandlerBuilder MapNearFixCustomerBookingHistory(this IEndpointRouteBuilder endpoints) =>
        MapHistory(endpoints, CustomerPath, BookingActorRole.Customer);

    public static RouteHandlerBuilder MapNearFixProviderBookingHistory(this IEndpointRouteBuilder endpoints) =>
        MapHistory(endpoints, ProviderPath, BookingActorRole.Provider);

    private static RouteHandlerBuilder MapHistory(
        IEndpointRouteBuilder endpoints, string path, BookingActorRole role) =>
        endpoints.MapGet(path, (HttpContext httpContext,
            [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext,
            [FromServices] IDataProtectionProvider dataProtection) =>
            ReadAsync(path, role, httpContext, actorResolver, dbContext, dataProtection))
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        string path,
        BookingActorRole role,
        HttpContext httpContext,
        JwtBookingActorResolver actorResolver,
        AranDbContext dbContext,
        IDataProtectionProvider dataProtection)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        var resolved = await actorResolver.ResolveAsync(httpContext);
        if (resolved is not { } actor || actor.Role != role)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var parameters = httpContext.Request.Query;
        var pageSize = DefaultPageSize;
        if (parameters.TryGetValue("limit", out var limits) &&
            (limits.Count != 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)
                || pageSize is < 1 or > MaxPageSize))
            return Results.BadRequest();

        string? status = null;
        if (parameters.TryGetValue("status", out var statuses))
        {
            if (statuses.Count != 1 || statuses[0] is not (BookingStatus.Pending or BookingStatus.ProviderConfirmed
                or BookingStatus.OnTheWay or BookingStatus.WorkFinished or BookingStatus.Completed))
                return Results.BadRequest();

            status = statuses[0];
        }

        if (!TryReadBound(parameters, "fromUtc", out var fromUtc) ||
            !TryReadBound(parameters, "toUtc", out var toUtc) || fromUtc > toUtc)
            return Results.BadRequest();

        Guid? categoryId = null;
        if (parameters.TryGetValue("categoryId", out var categories))
        {
            if (categories.Count != 1 || !Guid.TryParse(categories[0], out var id) || id == Guid.Empty)
                return Results.BadRequest();

            categoryId = id;
        }

        string? search = null;
        Guid? searchId = null;
        if (parameters.TryGetValue("search", out var searches))
        {
            if (searches.Count != 1 || searches[0] is not { Length: <= MaxSearchLength } value ||
                string.IsNullOrWhiteSpace(value))
                return Results.BadRequest();

            search = value.Trim();
            if (Guid.TryParse(search, out var bookingId))
            {
                searchId = bookingId;
                search = bookingId.ToString("D");
            }
        }

        var cancellationToken = httpContext.RequestAborted;
        var bookingsQuery = dbContext.Bookings.AsNoTracking();
        var query = role == BookingActorRole.Customer
            ? bookingsQuery.Where(booking => booking.CustomerId == actor.Id)
            : bookingsQuery.Where(booking => booking.ProviderId == actor.Id);

        if (status is not null)
            query = query.Where(booking => booking.Status == status);

        if (fromUtc is { } from)
            query = query.Where(booking => booking.CreatedAtUtc >= from);
        if (toUtc is { } to)
            query = query.Where(booking => booking.CreatedAtUtc <= to);

        if (categoryId is { } category)
            query = query.Where(booking => booking.CategoryId == category);

        if (searchId is { } exactId)
            query = query.Where(booking => booking.Id == exactId);
        else if (search is not null)
            query = query.Where(booking => booking.ServiceName.Contains(search));

        var cursorProtector = dataProtection.CreateProtector("NearFix.BookingHistory.Cursor.v1",
            role.ToString(), actor.Id.ToString("D"), status ?? "none", FormatBound(fromUtc) ?? "none", FormatBound(toUtc) ?? "none");

        if (categoryId is { } cursorCategory)
            cursorProtector = cursorProtector.CreateProtector($"category:{cursorCategory:D}");

        if (search is not null)
            cursorProtector = cursorProtector.CreateProtector("search", search);

        // Verify the cursor scope, then resolve its anchor within the filtered query.
        if (parameters.TryGetValue("cursor", out var cursors))
        {
            if (cursors.Count != 1 || !TryReadCursor(cursorProtector, cursors[0], out var cursorId))
                return Results.BadRequest();

            var anchor = await query.Where(booking => booking.Id == cursorId)
                .Select(booking => new { booking.Id, booking.RequestedAt })
                .SingleOrDefaultAsync(cancellationToken);
            if (anchor is null)
                return Results.BadRequest();

            query = query.Where(booking => booking.RequestedAt < anchor.RequestedAt ||
                (booking.RequestedAt <= anchor.RequestedAt && booking.Id.CompareTo(anchor.Id) > 0));
        }

        var bookings = await query.OrderByDescending(booking => booking.RequestedAt)
            .ThenBy(booking => booking.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);
        if (bookings.Count > pageSize)
        {
            bookings.RemoveAt(pageSize);
            var nextParameters = new Dictionary<string, string?>
            {
                ["limit"] = pageSize.ToString(CultureInfo.InvariantCulture),
                ["cursor"] = cursorProtector.Protect(bookings[^1].Id.ToString("D"))
            };
            if (status is not null)
                nextParameters["status"] = status;
            if (fromUtc.HasValue)
                nextParameters["fromUtc"] = FormatBound(fromUtc);
            if (toUtc.HasValue)
                nextParameters["toUtc"] = FormatBound(toUtc);

            if (categoryId is { } nextCategory)
                nextParameters["categoryId"] = nextCategory.ToString("D");

            if (search is not null)
                nextParameters["search"] = search;

            var next = QueryHelpers.AddQueryString(path, nextParameters);
            httpContext.Response.Headers.Link = $"<{next}>; rel=\"next\"";
        }

        return Results.Ok(bookings.Select(booking => BookingProgressService.Read(booking, actor)).ToArray());
    }

    private static bool TryReadBound(IQueryCollection query, string key, out DateTimeOffset? bound)
    {
        bound = null;
        if (!query.TryGetValue(key, out var values))
            return true;

        if (values.Count != 1 || values[0] is not { } value ||
            !(value.EndsWith('Z') || (value.Length >= 6 && value[^6] is '+' or '-' && value[^3] == ':')) ||
            !DateTimeOffset.TryParseExact(value, TimestampFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
            return false;

        bound = timestamp.ToUniversalTime();
        return true;
    }

    private static string? FormatBound(DateTimeOffset? timestamp) =>
        timestamp?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static bool TryReadCursor(IDataProtector protector, string? cursor, out Guid id)
    {
        id = default;
        if (string.IsNullOrEmpty(cursor) || cursor.Length > 512)
            return false;

        try
        {
            return Guid.TryParseExact(protector.Unprotect(cursor), "D", out id) && id != Guid.Empty;
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return false;
        }
    }
}
