using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Donations;

public class CreateDonationRequest : IValidatableObject
{
    [Required, StringLength(120), NotWhitespace]
    public string DonorName { get; set; } = string.Empty;

    [Required, StringLength(32), Phone, NotWhitespace]
    public string DonorPhone { get; set; } = string.Empty;

    [EmailAddress, StringLength(254)]
    public string? DonorEmail { get; set; }

    [Required, StringLength(500), NotWhitespace]
    public string CollectionAddress { get; set; } = string.Empty;

    [Range(typeof(decimal), "-90", "90")]
    public decimal? CollectionLatitude { get; set; }

    [Range(typeof(decimal), "-180", "180")]
    public decimal? CollectionLongitude { get; set; }

    [Required, EnumDataType(typeof(DonationDeliveryMethod))]
    public DonationDeliveryMethod? DeliveryMethod { get; set; }

    /// <summary>Approved relief need this donation is given to. Required for volunteer collection tasks.</summary>
    public Guid? ReliefRequestId { get; set; }

    [Required, MinLength(1)]
    public List<DonationItemRequest>? Items { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (CollectionLatitude.HasValue != CollectionLongitude.HasValue)
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(CollectionLatitude), nameof(CollectionLongitude)]);

        if (Items is null || Items.Count == 0)
            yield return new ValidationResult("At least one donation item is required.", [nameof(Items)]);

        if (Items?.Any(item => item is null) == true)
            yield return new ValidationResult("Donation items cannot contain null entries.", [nameof(Items)]);
    }
}

public class DonationItemRequest
{
    [Required, EnumDataType(typeof(DonationCategory))]
    public DonationCategory? Category { get; set; }

    [Required, StringLength(120), NotWhitespace]
    public string Name { get; set; } = string.Empty;

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal Quantity { get; set; }

    [Required, StringLength(40), NotWhitespace]
    public string UnitOfMeasurement { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Description { get; set; }
}

public class UpdateDonationRequest : IValidatableObject
{
    public bool? Withdraw { get; set; }

    [StringLength(120), NotWhitespace]
    public string? DonorName { get; set; }

    [StringLength(32), Phone, NotWhitespace]
    public string? DonorPhone { get; set; }

    [EmailAddress, StringLength(254)]
    public string? DonorEmail { get; set; }

    public bool ClearEmail { get; set; }

    [StringLength(500), NotWhitespace]
    public string? CollectionAddress { get; set; }

    [Range(typeof(decimal), "-90", "90")]
    public decimal? CollectionLatitude { get; set; }

    [Range(typeof(decimal), "-180", "180")]
    public decimal? CollectionLongitude { get; set; }

    [EnumDataType(typeof(DonationDeliveryMethod))]
    public DonationDeliveryMethod? DeliveryMethod { get; set; }

    public List<DonationItemRequest>? Items { get; set; }

    /// <summary>For partial updates, null means no change; field-clearing is not supported.</summary>

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Withdraw == true && HasEdits())
            yield return new ValidationResult("Withdrawal cannot be combined with donation edits.", [nameof(Withdraw)]);

        if (ClearEmail && DonorEmail is not null)
            yield return new ValidationResult("ClearEmail cannot be combined with a supplied email.", [nameof(ClearEmail), nameof(DonorEmail)]);

        if (Withdraw != true && !HasEdits())
            yield return new ValidationResult("Supply at least one editable property or set Withdraw to true.");

        if (CollectionLatitude.HasValue != CollectionLongitude.HasValue)
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(CollectionLatitude), nameof(CollectionLongitude)]);

        if (Items is { Count: 0 })
            yield return new ValidationResult("When supplied, items must contain at least one item.", [nameof(Items)]);

        if (Items?.Any(item => item is null) == true)
            yield return new ValidationResult("Donation items cannot contain null entries.", [nameof(Items)]);
    }

    private bool HasEdits() =>
        DonorName is not null || DonorPhone is not null || DonorEmail is not null || ClearEmail ||
        CollectionAddress is not null || CollectionLatitude.HasValue || CollectionLongitude.HasValue ||
        DeliveryMethod.HasValue || Items is not null;
}

public class ReviewDonationRequest : IValidatableObject
{
    [EnumDataType(typeof(DonationStatus))]
    public DonationStatus Status { get; set; }

    [StringLength(1000)]
    public string? Reason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Status is not DonationStatus.Accepted and not DonationStatus.Rejected)
            yield return new ValidationResult("Review status must be Accepted or Rejected.", [nameof(Status)]);

        if (Status == DonationStatus.Rejected && string.IsNullOrWhiteSpace(Reason))
            yield return new ValidationResult("A reason is required when rejecting a donation.", [nameof(Reason)]);
    }
}

public class DonationResponse
{
    public Guid Id { get; set; }

    public DonationStatus Status { get; set; }

    public DonationDeliveryMethod DeliveryMethod { get; set; }
    public Guid? ReliefRequestId { get; set; }

    public IReadOnlyList<DonationItemResponse> Items { get; set; } = [];

    public IReadOnlyList<DonationStatusHistoryResponse> StatusHistory { get; set; } = [];

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public class DonationItemResponse
{
    public Guid Id { get; set; }

    public DonationCategory Category { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Quantity { get; set; }

    public string UnitOfMeasurement { get; set; } = string.Empty;

    public string? Description { get; set; }
}

public class DonationStatusHistoryResponse
{
    public DonationStatus? PreviousStatus { get; set; }

    public DonationStatus NewStatus { get; set; }

    public string? Reason { get; set; }

    public DateTime TimestampUtc { get; set; }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
internal sealed class NotWhitespaceAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) =>
        value is not string text || !string.IsNullOrWhiteSpace(text);
}
