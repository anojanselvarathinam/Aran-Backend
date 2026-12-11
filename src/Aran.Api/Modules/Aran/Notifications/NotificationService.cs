using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class NotificationService(AranDbContext db, TimeProvider clock, IHttpContextAccessor httpContext)
    : INotificationWriter, INotificationInbox
{
    public Guid Stage(NotificationWriteRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserId == Guid.Empty || request.ReferenceId == Guid.Empty
            || request.EventId == Guid.Empty)
            throw new ValidationException("Notification identifiers must be non-empty UUIDs.");
        var content = NotificationContent.For(request.NotificationType);
        var notification = new Notification(request, content.Module, content.Title, content.Message, clock.GetUtcNow().UtcDateTime);
        cancellationToken.ThrowIfCancellationRequested();
        db.Notifications.Add(notification);
        return notification.NotificationId;
    }

    public async Task<NotificationPage> GetAsync(NotificationQuery query, CancellationToken cancellationToken = default)
    {
        var recipient = RecipientId();
        ArgumentNullException.ThrowIfNull(query);
        Validator.ValidateObject(query, new ValidationContext(query), validateAllProperties: true);
        var notifications = db.Notifications.AsNoTracking().Where(x => x.UserId == recipient);
        var total = await notifications.LongCountAsync(cancellationToken);
        var page = await notifications.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.NotificationId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return new NotificationPage(page.Select(ToResponse).ToList(), query.Page, query.PageSize, total);
    }

    public Task<long> GetUnreadCountAsync(CancellationToken cancellationToken = default)
    {
        var recipient = RecipientId();
        return db.Notifications.AsNoTracking().LongCountAsync(x => x.UserId == recipient && !x.IsRead, cancellationToken);
    }

    public async Task<bool> MarkReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var recipient = RecipientId();
        if (id == Guid.Empty) throw new ValidationException("Notification ID must be a non-empty UUID.");
        var owned = db.Notifications.Where(x => x.UserId == recipient && x.NotificationId == id);
        var now = clock.GetUtcNow().UtcDateTime;
        // Predicate and timestamp update execute together: retries cannot overwrite a prior read timestamp.
        var updated = await owned.Where(x => !x.IsRead).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.IsRead, true).SetProperty(x => x.ReadAt, (DateTime?)now), cancellationToken);
        return updated != 0 || await owned.AsNoTracking().AnyAsync(cancellationToken);
    }

    public async Task MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        var recipient = RecipientId();
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Notifications.Where(x => x.UserId == recipient && !x.IsRead).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.IsRead, true).SetProperty(x => x.ReadAt, (DateTime?)now), cancellationToken);
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        var recipient = RecipientId();
        await db.Notifications.Where(x => x.UserId == recipient).ExecuteDeleteAsync(cancellationToken);
    }

    private Guid RecipientId()
    {
        // Production JWT validation has MapInboundClaims=false. Fail closed on absent/ambiguous subjects.
        var subjects = httpContext.HttpContext?.User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty)
            throw new UnauthorizedAccessException("A valid authenticated subject is required.");
        if (!db.Users.Any(x => x.UserId == id && x.AccountStatus == "active"))
            throw new UnauthorizedAccessException("An active account is required.");
        return id;
    }

    private static NotificationResponse ToResponse(Notification notification)
    {
        // Render reviewed content on reads too, so unsafe legacy/direct-SQL text is never disclosed.
        var content = NotificationContent.For(notification.NotificationType);
        return new(notification.NotificationId, content.Module, content.Title, content.Message,
            notification.NotificationType, notification.ReferenceId, notification.IsRead, notification.ReadAt, notification.CreatedAt);
    }
}
