using Aran.Api.DTOs;

namespace Aran.Api.Infrastructure.Persistence.Entities;

public sealed class Notification
{
    private Notification() { }

    internal Notification(NotificationWriteRequest request, NotificationModule module, string title, string message, DateTime createdAt)
    {
        NotificationId = Guid.NewGuid();
        UserId = request.UserId;
        Module = module;
        Title = title;
        Message = message;
        NotificationType = request.NotificationType;
        ReferenceId = request.ReferenceId;
        EventId = request.EventId;
        CreatedAt = createdAt;
    }

    public Guid NotificationId { get; private set; }
    public Guid UserId { get; private set; }
    public NotificationModule Module { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public NotificationType NotificationType { get; private set; }
    public Guid? ReferenceId { get; private set; }
    public Guid? EventId { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime? ReadAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
}
