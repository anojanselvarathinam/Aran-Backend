using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingDashboardEndpoint
{
    private const int MaxCategoryResults = 100;

    public static void MapNearFixBookingDashboards(this IEndpointRouteBuilder endpoints)
    {
        MapDashboard(endpoints, "/api/nearfix/bookings/dashboard", BookingActorRole.Customer);
        MapDashboard(endpoints, "/api/nearfix/provider/bookings/dashboard", BookingActorRole.Provider);
        MapDashboard(endpoints, "/api/nearfix/bookings/dashboard/categories", BookingActorRole.Customer, byCategory: true);
        MapDashboard(endpoints, "/api/nearfix/provider/bookings/dashboard/categories", BookingActorRole.Provider, byCategory: true);
    }

    private static void MapDashboard(IEndpointRouteBuilder endpoints, string path, BookingActorRole role, bool byCategory = false) =>
        endpoints.MapGet(path, (HttpContext context, [FromServices] JwtBookingActorResolver actorResolver,
            [FromServices] AranDbContext dbContext) => ReadAsync(role, byCategory, context, actorResolver, dbContext))
            .WithMetadata(new NoStoreBearerChallenge(),
                new Aran.Api.Configuration.NearFixDevelopmentStartup.QueryFields(["fromUtc", "toUtc", "categoryId"]))
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .Produces(400).Produces(401).Produces(403)
            .Produces(200, byCategory ? typeof(CategoryBookingCounts[]) : typeof(BookingCounts));

    private static async Task<IResult> ReadAsync(
        BookingActorRole role, bool byCategory, HttpContext context,
        JwtBookingActorResolver actorResolver, AranDbContext dbContext)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(context) is not { } actor || actor.Role != role)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var query = context.Request.Query;
        if (!BookingCreationDateFilter.TryReadBound(query, "fromUtc", out var fromUtc) ||
            !BookingCreationDateFilter.TryReadBound(query, "toUtc", out var toUtc) || fromUtc > toUtc)
            return Results.BadRequest();

        var bookings = dbContext.Bookings.AsNoTracking();
        var scoped = role == BookingActorRole.Customer
            ? bookings.Where(booking => booking.CustomerId == actor.Id)
            : bookings.Where(booking => booking.ProviderId == actor.Id);
        if (fromUtc is { } from)
            scoped = scoped.Where(booking => booking.CreatedAtUtc >= from);
        if (toUtc is { } to)
            scoped = scoped.Where(booking => booking.CreatedAtUtc <= to);

        // Scope dashboard drill-downs to the same persisted category ID used by booking history.
        if (query.TryGetValue("categoryId", out var categories))
        {
            if (categories.Count != 1 || !Guid.TryParse(categories[0], out var categoryId) || categoryId == Guid.Empty)
                return Results.BadRequest();

            scoped = scoped.Where(booking => booking.CategoryId == categoryId);
        }

        if (byCategory)
            return Results.Ok(await ReadCategoryCountsAsync(scoped, dbContext, context.RequestAborted));

        var counts = await scoped.GroupBy(booking => booking.Status)
            .Select(group => new { Status = group.Key, Count = group.LongCount() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, context.RequestAborted);

        return Results.Ok(new BookingCounts(counts.GetValueOrDefault(BookingStatus.Pending),
            counts.GetValueOrDefault(BookingStatus.ProviderConfirmed), counts.GetValueOrDefault(BookingStatus.OnTheWay),
            counts.GetValueOrDefault(BookingStatus.WorkFinished), counts.GetValueOrDefault(BookingStatus.Completed)));
    }

    private static Task<List<CategoryBookingCounts>> ReadCategoryCountsAsync(
        IQueryable<Booking> scoped, AranDbContext dbContext, CancellationToken cancellationToken)
    {
        // Historical bookings can still reference inactive categories. Unmatched IDs have no catalog entry.
        var query = from booking in scoped
                    join category in dbContext.ServiceCategories.AsNoTracking() on booking.CategoryId equals category.Id
                    group booking by new { category.Id, category.Name } into categoryBookings
                    orderby categoryBookings.Key.Name, categoryBookings.Key.Id
                    select new CategoryBookingCounts(
                        categoryBookings.Key.Id,
                        categoryBookings.Key.Name,
                        categoryBookings.LongCount(booking => booking.Status == BookingStatus.Pending),
                        categoryBookings.LongCount(booking => booking.Status == BookingStatus.ProviderConfirmed),
                        categoryBookings.LongCount(booking => booking.Status == BookingStatus.OnTheWay),
                        categoryBookings.LongCount(booking => booking.Status == BookingStatus.WorkFinished),
                        categoryBookings.LongCount(booking => booking.Status == BookingStatus.Completed));

        return query.Take(MaxCategoryResults).ToListAsync(cancellationToken);
    }

    private sealed record BookingCounts(long Pending, long ProviderConfirmed, long OnTheWay, long WorkFinished, long Completed);

    private sealed record CategoryBookingCounts(
        Guid CategoryId, string CategoryName, long Pending, long ProviderConfirmed, long OnTheWay,
        long WorkFinished, long Completed);
}
