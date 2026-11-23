using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;

namespace Aran.Api.Configuration;

internal static class NearFixDevelopmentStartup
{
    internal const string EnabledKey = "NearFix:DevelopmentApi:Enabled";

    internal static bool IsEnabled(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment() || builder.Configuration[EnabledKey] is not { } value)
            return false;

        return bool.TryParse(value, out var enabled)
            ? enabled
            : throw new InvalidOperationException($"{EnabledKey} must be true or false.");
    }

    internal static void AddNearFixDevelopmentServices(this IServiceCollection services)
    {
        services.AddScoped<BookingChatService>();
        services.AddScoped<BookingConfirmationService>();
        services.AddScoped<BookingCompletionService>();
        services.AddScoped<BookingReviewService>();
    }

    internal static void MapNearFixDevelopmentApi(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<ActorAccess>() is { } access)
            {
                context.Response.Headers.CacheControl = "no-store";
                var resolver = context.RequestServices.GetRequiredService<JwtBookingActorResolver>();
                if (await resolver.ResolveAsync(context) is not { } actor ||
                    (access.Role is { } required && actor.Role != required))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }

            await next(context);
        });

        var mapped = PrivateGroup(app);
        var customer = PrivateGroup(app, BookingActorRole.Customer);
        var provider = PrivateGroup(app, BookingActorRole.Provider);

        mapped.MapNearFixBookingSummary().Produces<BookingSummary>().Produces(404).Produces(401).Produces(403);
        mapped.MapNearFixBookingMessageHistory()
            .WithMetadata(new QueryFields(["limit", "cursor"])).Produces<ChatItem[]>().Produces(400).Produces(404).Produces(401).Produces(403);
        mapped.MapNearFixBookingMessageSend().Produces<MessageReceipt>(201).Produces(400).Produces(404).Produces(401).Produces(403);
        provider.MapNearFixBookingStatus().Produces(204).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        provider.MapNearFixCashAcknowledgment().Produces(204).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        customer.MapNearFixBookingPaymentMethod().Produces(204).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        customer.MapNearFixOnlineDemoCheckout()
            .WithSummary("Simulate online checkout without processing a payment")
            .Produces<SimulationReceipt>().Produces(400).Produces(404).Produces(401).Produces(403);
        customer.MapNearFixWorkConfirmation().Produces(204).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        customer.MapNearFixBookingCompletion().Produces(204).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        customer.MapNearFixBookingReview().Produces<ReviewReceipt>(201).Produces(400).Produces(404).Produces(409).Produces(401).Produces(403);
        customer.MapNearFixBookingReviewReadback().Produces<ReviewDetails>().Produces(404).Produces(401).Produces(403);

        var history = app.MapGroup("");
        var historyFields = new QueryFields(["limit", "cursor", "status", "fromUtc", "toUtc", "categoryId"]);
        history.MapNearFixCustomerBookingHistory().WithMetadata(historyFields).Produces<BookingSummary[]>().Produces(400).Produces(401).Produces(403);
        history.MapNearFixProviderBookingHistory().WithMetadata(historyFields).Produces<BookingSummary[]>().Produces(400).Produces(401).Produces(403);
        app.MapNearFixBookingDashboards();
    }

    private static RouteGroupBuilder PrivateGroup(WebApplication app, BookingActorRole? role = null) =>
        app.MapGroup("").WithMetadata(new ActorAccess(role), new NoStoreBearerChallenge());

    private sealed record ActorAccess(BookingActorRole? Role);
    internal sealed record QueryFields(string[] Names);
    private sealed record ChatItem(Guid MessageId, string? SenderRole, string Text, DateTimeOffset CreatedAtUtc);
    private sealed record MessageReceipt(Guid MessageId, DateTimeOffset CreatedAtUtc);
    private sealed record SimulationReceipt(Guid BookingId, string Status);
    private sealed record ReviewReceipt(Guid ReviewId);
    private sealed record ReviewDetails(Guid ReviewId, int Rating, string? Comment, DateTimeOffset CreatedAtUtc);
}
