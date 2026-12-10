using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

[JsonConverter(typeof(JsonStringEnumConverter<AuditModule>))]
public enum AuditModule { Shared, NearFix, RescueLink }
[JsonConverter(typeof(JsonStringEnumConverter<AuditAction>))]
public enum AuditAction { Created, Updated, Deleted, StatusChanged, RoleAssigned, RoleRemoved }
[JsonConverter(typeof(JsonStringEnumConverter<AuditEntityType>))]
public enum AuditEntityType { User, Role, UserRole, UserProfile, Provider, ServiceCategory, TransportSetting, JobResolution, CommissionSetting, NearFixComplaint, ServiceLabourCharge, SosRequest, EmergencyContact, BookingCancellationRequest }

public sealed class AuditLogQuery : IValidatableObject
{
    public Guid? ActorUserId { get; init; }
    [EnumDataType(typeof(AuditModule))]
    public AuditModule? Module { get; init; }
    [EnumDataType(typeof(AuditAction))]
    public AuditAction? Action { get; init; }
    [EnumDataType(typeof(AuditEntityType))]
    public AuditEntityType? EntityType { get; init; }
    public Guid? EntityId { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ActorUserId == Guid.Empty || EntityId == Guid.Empty)
            yield return new ValidationResult("Identifiers must be non-empty UUIDs.", [nameof(ActorUserId), nameof(EntityId)]);
        if (From.HasValue && To.HasValue && From > To)
            yield return new ValidationResult("From must not be later than To.", [nameof(From), nameof(To)]);
    }
}

// Internal callers supply identifiers and reviewed operational changes, never entity snapshots.
public sealed record AuditLogWriteRequest(Guid? ActorUserId, AuditModule Module, AuditAction Action,
    AuditEntityType EntityType, Guid? EntityId, JsonElement? OldValues = null, JsonElement? NewValues = null);

public sealed record AuditLogResponse(Guid AuditId, Guid? ActorUserId, AuditModule Module, AuditAction Action,
    AuditEntityType EntityType, Guid? EntityId, JsonElement? OldValues, JsonElement? NewValues, DateTime CreatedAt);

public sealed record AuditLogPage(IReadOnlyList<AuditLogResponse> Items, int Page, int PageSize, long TotalCount);
