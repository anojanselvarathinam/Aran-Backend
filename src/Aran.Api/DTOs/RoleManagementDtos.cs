using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AssignRoleRequest : IValidatableObject
{
    [JsonRequired]
    public Guid RoleId { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RoleId == Guid.Empty)
            yield return new ValidationResult("Role ID must be a non-empty UUID.", [nameof(RoleId)]);
    }
}

public sealed record RoleResponse(Guid RoleId, string RoleCode, string Scope);
public sealed record AssignedRoleResponse(Guid RoleId, string RoleCode, string Scope, DateTimeOffset AssignedAt);
