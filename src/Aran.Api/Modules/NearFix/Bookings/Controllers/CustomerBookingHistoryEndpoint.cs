using System.Globalization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class CustomerBookingHistoryEndpoint
{
    private const string Path = "/api/nearfix/bookings";
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    public static RouteHandlerBuilder MapNearFixCustomerBookingHistory(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(Path, ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer } customer)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var parameters = httpContext.Request.Query;
        var pageSize = DefaultPageSize;
        if (parameters.TryGetValue("limit", out var limits) &&
            (limits.Count != 1 || !int.TryParse(limits[0], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)
                || pageSize is < 1 or > MaxPageSize))
            return Results.BadRequest();

        var cancellationToken = httpContext.RequestAborted;
        var query = dbContext.Bookings.AsNoTracking().Where(booking => booking.CustomerId == customer.Id);

        // Resolve the page anchor within the same customer scope as the history query.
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
            var next = QueryHelpers.AddQueryString(Path, new Dictionary<string, string?>
            {
                ["limit"] = pageSize.ToString(CultureInfo.InvariantCulture),
                ["cursor"] = bookings[^1].Id.ToString("D")
            });
            httpContext.Response.Headers.Link = $"<{next}>; rel=\"next\"";
        }

        return Results.Ok(bookings.Select(booking => BookingProgressService.Read(booking, customer)).ToArray());
    }
}
