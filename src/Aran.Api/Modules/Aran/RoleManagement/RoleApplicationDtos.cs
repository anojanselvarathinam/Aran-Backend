using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateRoleApplicationRequest : IValidatableObject
{
    [Required]
    public string RoleCode { get; init; } = string.Empty;
    private string _reason = string.Empty;
    [Required, StringLength(1000), RegularExpression("[^\\u0000]*", ErrorMessage = "Reason must not contain null characters.")]
    public string Reason { get => _reason; init => _reason = value?.Trim() ?? string.Empty; }
    [StringLength(150), RegularExpression("[^\\u0000]*")]
    public string? Specialization { get; init; }
    [Range(0, 80)]
    public int? ExperienceYears { get; init; }
    [StringLength(250), RegularExpression("[^\\u0000]*")]
    public string? ServiceArea { get; init; }
    [StringLength(2000), RegularExpression("[^\\u0000]*")]
    public string? ProfessionalDescription { get; init; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RoleCode == "service_provider" && (string.IsNullOrWhiteSpace(Specialization) || ExperienceYears is null
            || string.IsNullOrWhiteSpace(ServiceArea) || string.IsNullOrWhiteSpace(ProfessionalDescription)))
            yield return new ValidationResult("Provider applications require specialization, experienceYears, serviceArea and professionalDescription.");
        if (RoleCode != "service_provider" && (Specialization is not null || ExperienceYears is not null || ServiceArea is not null || ProfessionalDescription is not null))
            yield return new ValidationResult("Professional information is only accepted for provider applications.");
    }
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
    [RegularExpression("service_provider|volunteer")]
    public string? RoleCode { get; init; }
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
    string Status, string? ReviewNotes, DateTime? ReviewedAt, DateTime CreatedAt, DateTime UpdatedAt,
    string? Specialization = null, int? ExperienceYears = null, string? ServiceArea = null, string? ProfessionalDescription = null);

public sealed record AdminRoleApplicationResponse(Guid ApplicationId, Guid UserId, Guid? ReviewedBy,
    string RoleCode, string Scope, string Reason, string Status, string? ReviewNotes,
    DateTime? ReviewedAt, DateTime CreatedAt, DateTime UpdatedAt,
    string? Specialization = null, int? ExperienceYears = null, string? ServiceArea = null, string? ProfessionalDescription = null)
{
    /// <summary>Applicant's registered details, filled only for the admin list/detail; never sent to applicants.</summary>
    public string? ApplicantName { get; init; }
    public string? ApplicantMobile { get; init; }
    public string? ApplicantEmail { get; init; }

    public RoleApplicationResponse ForApplicant() => new(ApplicationId, RoleCode, Scope, Reason, Status,
        ReviewNotes, ReviewedAt, CreatedAt, UpdatedAt, Specialization, ExperienceYears, ServiceArea, ProfessionalDescription);
}

public sealed record ProviderOnboardingStatus(Guid? ApplicationId, string? ApplicationStatus,
    string IdentityVerificationStatus, bool ProviderAccessEnabled, bool NicSubmissionAvailable);

public sealed record RoleApplicationPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);
