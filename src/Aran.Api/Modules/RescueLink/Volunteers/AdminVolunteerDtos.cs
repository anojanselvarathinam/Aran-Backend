using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>Filters for the administrator volunteer application listing.</summary>
public sealed class AdminVolunteerQuery : IValidatableObject
{
    public static readonly string[] ApplicationStatuses = ["Pending", "Approved", "Rejected", "Withdrawn"];

    public string? ApplicationStatus { get; init; }
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ApplicationStatus is not null && !ApplicationStatuses.Contains(ApplicationStatus, StringComparer.Ordinal))
            yield return new ValidationResult("applicationStatus must be Pending, Approved, Rejected or Withdrawn.", [nameof(ApplicationStatus)]);
    }
}

/// <summary>Filters for the administrator volunteer task listing.</summary>
public sealed class AdminVolunteerTaskQuery : IValidatableObject
{
    public string? Stage { get; init; }
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Stage is not null && !AdminVolunteerReadService.Stages.Contains(Stage, StringComparer.Ordinal))
            yield return new ValidationResult(
                $"stage must be one of: {string.Join(", ", AdminVolunteerReadService.Stages)}.", [nameof(Stage)]);
    }
}

/// <summary>One row per volunteer role application. TotalCount counts applications; DistinctVolunteerCount counts accounts.</summary>
public sealed record AdminVolunteerPage(
    IReadOnlyList<AdminVolunteerSummary> Items, int Page, int PageSize, long TotalCount, long DistinctVolunteerCount);

/// <summary>Values the applicant typed into the registration form. They are not verified by the server.</summary>
public sealed record AdminVolunteerDeclaredDetails(string? District, string? Availability);

public sealed record AdminVolunteerSummary(
    Guid ApplicationId,
    Guid UserId,
    string? DisplayName,
    string? AccountStatus,
    string ApplicationStatus,
    bool IsLatestApplication,
    bool HasVolunteerRole,
    DateTime SubmittedAtUtc,
    DateTime? ReviewedAtUtc,
    AdminVolunteerDeclaredDetails ApplicantDeclared,
    bool IsOnline,
    DateTime? LastSeenAtUtc,
    Guid? ActiveTaskId,
    int CompletedTaskCount);

public sealed record AdminVolunteerTaskPage(
    IReadOnlyList<AdminVolunteerTaskSummary> Items, int Page, int PageSize, long TotalCount);

public sealed record AdminVolunteerTaskSummary(
    Guid TaskId,
    string TaskCode,
    string Stage,
    bool IsOpen,
    Guid DonationId,
    Guid ReliefRequestId,
    string? PickupArea,
    string? DropoffArea,
    Guid? VolunteerUserId,
    string? VolunteerDisplayName,
    DateTime CreatedAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? CollectByUtc,
    bool CollectionOverdue,
    DateTime? PickedUpAtUtc,
    DateTime? DeliveredAtUtc,
    int ItemCount,
    bool IsPartialDelivery,
    string ReceiverConfirmation);

public sealed record AdminVolunteerTaskItem(
    Guid DeliveryItemId, string Name, string Category, string Unit,
    decimal PlannedQuantity, decimal PickedUpQuantity, decimal? ConfirmedQuantity, decimal? MissingQuantity);

public sealed record AdminVolunteerTaskAssignment(
    Guid AssignmentId, Guid VolunteerUserId, string? VolunteerDisplayName, string Status, bool IsCurrent,
    DateTime AssignedAtUtc, DateTime? RespondedAtUtc, string? EndReason);

public sealed record AdminVolunteerTaskEvent(
    string? PreviousStatus, string NewStatus, string? Reason, string ActorRole, DateTime TimestampUtc);

public sealed record AdminReceiverConfirmationSummary(
    string Status, DateTime? ConfirmedAtUtc, int ConfirmedItemCount, decimal TotalConfirmedQuantity, decimal TotalMissingQuantity);

public sealed record AdminVolunteerTaskDetail(
    AdminVolunteerTaskSummary Summary,
    DateTime UpdatedAtUtc,
    DateTime? PickupArrivedAtUtc,
    DateTime? DestinationArrivedAtUtc,
    IReadOnlyList<AdminVolunteerTaskItem> Items,
    IReadOnlyList<AdminVolunteerTaskAssignment> Assignments,
    IReadOnlyList<AdminVolunteerTaskEvent> History,
    AdminReceiverConfirmationSummary ReceiverConfirmation);
