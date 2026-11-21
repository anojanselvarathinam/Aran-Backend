using System.Globalization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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

    public static RouteHandlerBuilder MapNearFixCustomerBookingHistory(this IEndpointRouteBuilder endpoints) =>
        MapHistory(endpoints, CustomerPath, BookingActorRole.Customer);

    public static RouteHandlerBuilder MapNearFixProviderBookingHistory(this IEndpointRouteBuilder endpoints) =>
        MapHistory(endpoints, ProviderPath, BookingActorRole.Provider);

    private static RouteHandlerBuilder MapHistory(
        IEndpointRouteBuilder endpoints, string path, BookingActorRole role) =>
        endpoints.MapGet(path, (HttpContext httpContext,
            [FromServices] JwtBookingActorResolver actorResolver, [FromServices] AranDbContext dbContext) =>
            ReadAsync(path, role, httpContext, actorResolver, dbContext))
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        string path,
        BookingActorRole role,
        HttpContext httpContext,
        JwtBookingActorResolver actorResolver,
        AranDbContext dbContext)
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

        var cancellationToken = httpContext.RequestAborted;
        var bookingsQuery = dbContext.Bookings.AsNoTracking();
        var query = role == BookingActorRole.Customer
            ? bookingsQuery.Where(booking => booking.CustomerId == actor.Id)
            : bookingsQuery.Where(booking => booking.ProviderId == actor.Id);

        if (status is not null)
            query = query.Where(booking => booking.Status == status);

        // Resolve the anchor within the same actor and status scope as the page.
        if (parameters.TryGetValue("cursor", out var cursors))
        {
            if (cursors.Count != 1 || !Guid.TryParseExact(cursors[0], "D", out var cursorId) || cursorId == Guid.Empty)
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
                ["cursor"] = bookings[^1].Id.ToString("D")
            };
            if (status is not null)
                nextParameters["status"] = status;

            var next = QueryHelpers.AddQueryString(path, nextParameters);
            httpContext.Response.Headers.Link = $"<{next}>; rel=\"next\"";
        }

        return Results.Ok(bookings.Select(booking => BookingProgressService.Read(booking, actor)).ToArray());
    }
}
