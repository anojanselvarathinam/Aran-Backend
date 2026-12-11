using Aran.Api.DTOs;

namespace Aran.Api.Services;

public interface INotificationWriter
{
    /// <summary>Stages a reviewed notification in the scoped context without database I/O.</summary>
    /// <remarks>
    /// Only trusted backend event handlers select the recipient and reference. No arbitrary content is accepted.
    /// Save business changes and the notification together using the same context. For multiple saves, the caller
    /// owns the transaction. The returned ID is pending until commit; dispose the scope after rollback/failure.
    /// </remarks>
    Guid Stage(NotificationWriteRequest request, CancellationToken cancellationToken = default);
}

public interface INotificationInbox
{
    // Identity is resolved from the authenticated request, never method arguments or query/body IDs.
    Task<NotificationPage> GetAsync(NotificationQuery query, CancellationToken cancellationToken = default);
    Task<long> GetUnreadCountAsync(CancellationToken cancellationToken = default);
    // Mutations immediately execute owner-scoped conditional updates; they never call SaveChanges.
    // They participate in an existing caller transaction, if any, and do not synchronize tracked entities.
    Task<bool> MarkReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task MarkAllReadAsync(CancellationToken cancellationToken = default);
    // Deletes every notification owned by the signed-in user.
    Task ClearAllAsync(CancellationToken cancellationToken = default);
}
