using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Sos;

public sealed class SosSubmitDto : IValidatableObject
{
    [Required] public Guid ClientRequestId { get; init; }
    public bool IsForSelf { get; init; } = true;
    [StringLength(120)] public string? AffectedPersonName { get; init; }
    [StringLength(80)] public string? EmergencyCategory { get; init; }
    [StringLength(2000)] public string? Description { get; init; }
    [StringLength(30)] public string? ReporterPhone { get; init; }
    [StringLength(30)] public string? AffectedPersonPhone { get; init; }
    [StringLength(1000)] public string? LocationDescription { get; init; }
    [StringLength(300)] public string? NearbyLandmark { get; init; }
    [Range(-90, 90)] public double? Latitude { get; init; }
    [Range(-180, 180)] public double? Longitude { get; init; }
    [Range(0, 100000)] public double? LocationAccuracyMeters { get; init; }
    public DateTimeOffset? LocationCapturedAtUtc { get; init; }
    [Range(1, 100000)] public int? AffectedPeopleCount { get; init; }
    [StringLength(30)] public string? Urgency { get; init; }
    public List<Guid> SelectedEmergencyContactIds { get; init; } = [];
    public List<GuestEmergencyContactDto> GuestContacts { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ClientRequestId == Guid.Empty) yield return new ValidationResult("A non-empty clientRequestId is required.", [nameof(ClientRequestId)]);
        if (Latitude.HasValue != Longitude.HasValue) yield return new ValidationResult("Latitude and longitude must be provided together.", [nameof(Latitude), nameof(Longitude)]);
        if (Latitude is double lat && !double.IsFinite(lat) || Longitude is double lon && !double.IsFinite(lon)
            || LocationAccuracyMeters is double accuracy && (!double.IsFinite(accuracy) || accuracy < 0))
            yield return new ValidationResult("Location values must be finite and within range.");
        if (LocationCapturedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5)) yield return new ValidationResult("Location capture time cannot be in the future.", [nameof(LocationCapturedAtUtc)]);
        if (!string.IsNullOrWhiteSpace(ReporterPhone) && !SosPhone.IsValidMobile(ReporterPhone)) yield return new ValidationResult("Reporter phone must be a valid mobile number.", [nameof(ReporterPhone)]);
        if (!string.IsNullOrWhiteSpace(AffectedPersonPhone) && !SosPhone.IsValidMobile(AffectedPersonPhone)) yield return new ValidationResult("Affected person's phone must be a valid mobile number.", [nameof(AffectedPersonPhone)]);
        if (SelectedEmergencyContactIds.Count > 20 || GuestContacts.Count > 5) yield return new ValidationResult("At most 20 saved contacts or 5 guest contacts may be selected.");
        if (IsForSelf && !string.IsNullOrWhiteSpace(AffectedPersonName)) yield return new ValidationResult("Affected person name is only valid when the SOS is for another person.", [nameof(AffectedPersonName)]);
        if (!IsForSelf && string.IsNullOrWhiteSpace(AffectedPersonName)) yield return new ValidationResult("Affected person name is required when the SOS is for another person.", [nameof(AffectedPersonName)]);
    }
}

internal static class SosPhone
{
    internal static bool IsValidMobile(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length == 9 && digits[0] == '7') digits = "94" + digits;
        if (digits.Length == 10 && digits.StartsWith('0')) digits = "94" + digits[1..];
        return digits.Length is >= 10 and <= 15 && digits[0] != '0';
    }
}

public sealed record GuestEmergencyContactDto([Required, StringLength(100)] string Name, [Required, StringLength(30)] string PhoneNumber);
public sealed class EmergencyContactDto
{
    [Required, StringLength(100)] public required string Name { get; init; }
    [Required, StringLength(30)] public required string PhoneNumber { get; init; }
    [StringLength(60)] public string? Relationship { get; init; }
    public bool NotifyOnSos { get; init; } = true;
}
public sealed record EmergencyContactResponse(Guid Id, string Name, string PhoneNumber, string? Relationship, bool NotifyOnSos);
public sealed record SosSubmitResponse(Guid Id, Guid ClientRequestId, string ServerReceiptStatus, DateTimeOffset ServerReceivedAtUtc,
    string ReviewStatus, string PersonalSmsStatus, string DemonstrationReceiverStatus, string DemonstrationSmsStatus, string? ReceiverLabel,
    string? DemonstrationReceiverNumber, IReadOnlyList<SosRecipientDto> PersonalSmsRecipients, string CompactSmsPayload, bool Replayed);
public sealed record SosRecipientDto(string Name, string PhoneNumber);
public sealed record SosCommunicationStatusDto(string Target, string Status);
public sealed record SosHistoryResponse(string EventType, string? PreviousValue, string? NewValue, string ChangedBy, string? Note, DateTimeOffset ChangedAtUtc);
public sealed class SosAdminReviewDto
{
    [Required] public required string Status { get; init; }
    [StringLength(1000)] public string? Note { get; init; }
}
public sealed class SosLocationCorrectionDto : IValidatableObject
{
    [Range(-90, 90)] public double Latitude { get; init; }
    [Range(-180, 180)] public double Longitude { get; init; }
    [Required, StringLength(500)] public required string Reason { get; init; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!double.IsFinite(Latitude) || !double.IsFinite(Longitude)) yield return new ValidationResult("Coordinates must be finite.");
    }
}
