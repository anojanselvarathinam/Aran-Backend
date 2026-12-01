using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateRoleApplicationRequest
{
    [Required]
    public string RoleCode { get; init; } = string.Empty;
    private string _reason = string.Empty;
    [Required, StringLength(1000), RegularExpression("[^\\u0000]*", ErrorMessage = "Reason must not contain null characters.")]
    public string Reason { get => _reason; init => _reason = value?.Trim() ?? string.Empty; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReviewRoleApplicationRequest
{
    private string? _notes;
    // Applicant-visible feedback only, never confidential reviewer information.
    [StringLength(1000), RegularExpression("[^\\u0000]*", ErrorMessage = "Review notes must not contain null characters.")]
    public string? ReviewNotes { get => _notes; init => _notes = value?.Trim(); }
}

public sealed class RoleApplicationQuery : IValidatableObject
{
    public string? Status { get; init; }
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Status is not null and not ("Pending" or "Approved" or "Rejected" or "Withdrawn"))
            yield return new ValidationResult("Status must be Pending, Approved, Rejected or Withdrawn.", [nameof(Status)]);
    }
}

public sealed record RoleApplicationResponse(Guid ApplicationId, string RoleCode, string Scope, string Reason,
    string Status, string? ReviewNotes, DateTime? ReviewedAt, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record AdminRoleApplicationResponse(Guid ApplicationId, Guid UserId, Guid? ReviewedBy,
    string RoleCode, string Scope, string Reason, string Status, string? ReviewNotes,
    DateTime? ReviewedAt, DateTime CreatedAt, DateTime UpdatedAt)
{
    public RoleApplicationResponse ForApplicant() => new(ApplicationId, RoleCode, Scope, Reason, Status,
        ReviewNotes, ReviewedAt, CreatedAt, UpdatedAt);
}

public sealed record RoleApplicationPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);
