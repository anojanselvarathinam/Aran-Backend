using Aran.Api.DTOs;

namespace Aran.Api.Infrastructure.Persistence.Entities;

public sealed class AuditLog
{
    private AuditLog() { }

    internal AuditLog(AuditLogWriteRequest request, string? oldValues, string? newValues, DateTime createdAt)
    {
        AuditId = Guid.NewGuid();
        ActorUserId = request.ActorUserId;
        Module = request.Module;
        Action = request.Action;
        EntityType = request.EntityType;
        EntityId = request.EntityId;
        OldValues = oldValues;
        NewValues = newValues;
        CreatedAt = createdAt;
    }

    public Guid AuditId { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public AuditModule Module { get; private set; }
    public AuditAction Action { get; private set; }
    public AuditEntityType EntityType { get; private set; }
    public Guid? EntityId { get; private set; }
    public string? OldValues { get; private set; }
    public string? NewValues { get; private set; }
    public DateTime CreatedAt { get; private set; }
}
