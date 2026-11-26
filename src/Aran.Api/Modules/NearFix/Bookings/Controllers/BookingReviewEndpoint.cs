using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingReviewEndpoint
{
    public static RouteHandlerBuilder MapNearFixBookingReview(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/nearfix/bookings/{bookingId:guid}/review", CreateAsync)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    public static RouteHandlerBuilder MapNearFixBookingReviewReadback(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/nearfix/bookings/{bookingId:guid}/review", ReadAsync)
            .WithMetadata(new NoStoreBearerChallenge())
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

    private static async Task<IResult> ReadAsync(
        Guid bookingId,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] AranDbContext dbContext)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer } customer)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null || !customer.IsParticipant(booking))
            return Results.NotFound();

        var review = await dbContext.Set<BookingReview>().AsNoTracking()
            .Where(row => row.BookingId == bookingId)
            .Select(row => new { reviewId = row.Id, row.Rating, row.Comment, row.CreatedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);

        return review is null ? Results.NotFound() : Results.Ok(review);
    }

    private static async Task<IResult> CreateAsync(
        Guid bookingId,
        ReviewRequest request,
        HttpContext httpContext,
        [FromServices] JwtBookingActorResolver actorResolver,
        [FromServices] BookingReviewService reviews,
        [FromServices] AranDbContext dbContext)
    {
        if (await actorResolver.ResolveAsync(httpContext) is not { Role: BookingActorRole.Customer } customer)
            return Results.NotFound();

        var cancellationToken = httpContext.RequestAborted;
        var booking = await dbContext.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken);
        if (booking is null)
            return Results.NotFound();

        BookingReview review;
        try
        {
            review = reviews.Create(booking, customer, request.Rating, request.Comment, []);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.NotFound();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest();
        }

        var storedReviews = dbContext.Set<BookingReview>();
        if (await storedReviews.AnyAsync(row => row.BookingId == bookingId, cancellationToken))
            return Results.Conflict();

        storedReviews.Add(review);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            TableName: nameof(BookingReview),
            ConstraintName: "IX_BookingReview_BookingId"
        } || error.InnerException is SqlException sql &&
            sql.Errors.Cast<SqlError>().Any(item => item.Number == 2601 &&
                item.Message.Contains("'IX_BookingReview_BookingId'", StringComparison.Ordinal) &&
                item.Message.Contains("'dbo.BookingReview'", StringComparison.Ordinal)))
        {
            return Results.Conflict();
        }

        return Results.Json(new { reviewId = review.Id }, statusCode: StatusCodes.Status201Created);
    }

    private sealed record ReviewRequest(int Rating, string? Comment);
}
