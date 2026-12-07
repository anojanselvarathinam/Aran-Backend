using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

public class CreateReliefHubRequest : IValidatableObject
{
    [Required, StringLength(120), ReliefNotWhitespace]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(500), ReliefNotWhitespace]
    public string Address { get; set; } = string.Empty;

    [Required, StringLength(100), ReliefNotWhitespace]
    public string District { get; set; } = string.Empty;

    [Range(typeof(decimal), "-90", "90")]
    public decimal? Latitude { get; set; }

    [Range(typeof(decimal), "-180", "180")]
    public decimal? Longitude { get; set; }

    [StringLength(120)]
    public string? ContactName { get; set; }

    [Phone, StringLength(32)]
    public string? ContactPhone { get; set; }

    [EmailAddress, StringLength(254)]
    public string? ContactEmail { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Latitude.HasValue != Longitude.HasValue)
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(Latitude), nameof(Longitude)]);
    }
}

/// <summary>PUT replacement request; omitted nullable fields replace existing values with null.</summary>
public class UpdateReliefHubRequest : IValidatableObject
{
    [Required, StringLength(120), ReliefNotWhitespace]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(500), ReliefNotWhitespace]
    public string Address { get; set; } = string.Empty;

    [Required, StringLength(100), ReliefNotWhitespace]
    public string District { get; set; } = string.Empty;

    [Range(typeof(decimal), "-90", "90")]
    public decimal? Latitude { get; set; }

    [Range(typeof(decimal), "-180", "180")]
    public decimal? Longitude { get; set; }

    [StringLength(120)]
    public string? ContactName { get; set; }

    [Phone, StringLength(32)]
    public string? ContactPhone { get; set; }

    [EmailAddress, StringLength(254)]
    public string? ContactEmail { get; set; }

    [Required]
    public bool? IsActive { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Latitude.HasValue != Longitude.HasValue)
            yield return new ValidationResult("Latitude and longitude must be supplied together.", [nameof(Latitude), nameof(Longitude)]);
    }
}

/// <summary>General response with contact information and coordinates withheld.</summary>
public class ReliefHubResponse
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string District { get; set; } = string.Empty;

    public bool IsActive { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public class InventoryItemResponse
{
    public Guid Id { get; set; }

    public Guid ReliefHubId { get; set; }

    public string Name { get; set; } = string.Empty;

    public DonationCategory Category { get; set; }

    public string UnitOfMeasurement { get; set; } = string.Empty;

    public decimal AvailableQuantity { get; set; }

    public decimal ReservedQuantity { get; set; }

    public decimal DistributedQuantity { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public class CreateInventoryReceiptRequest
{
    [Required, NonEmptyGuid]
    public Guid? ReliefHubId { get; set; }

    [Required, NonEmptyGuid]
    public Guid? DonationId { get; set; }

    [Required, NonEmptyGuid]
    public Guid? DonationItemId { get; set; }

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal ReceivedQuantity { get; set; }

    [Required, StringLength(128), ReliefNotWhitespace]
    public string ReceiptOperationReference { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Notes { get; set; }
}

public class CreateInventoryAllocationRequest
{
    [Required, NonEmptyGuid]
    public Guid? InventoryItemId { get; set; }

    [Required, NonEmptyGuid]
    public Guid? ReliefRequestId { get; set; }

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal Quantity { get; set; }
}

public class CreateInventoryTransferRequest : IValidatableObject
{
    [Required, NonEmptyGuid]
    public Guid? SourceInventoryItemId { get; set; }

    [Required, NonEmptyGuid]
    public Guid? SourceReliefHubId { get; set; }

    [Required, NonEmptyGuid]
    public Guid? DestinationReliefHubId { get; set; }

    [Range(typeof(decimal), "0.0000001", "1000000")]
    public decimal Quantity { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (SourceReliefHubId.HasValue && DestinationReliefHubId.HasValue && SourceReliefHubId == DestinationReliefHubId)
            yield return new ValidationResult("Source and destination hubs must differ.", [nameof(SourceReliefHubId), nameof(DestinationReliefHubId)]);
    }
}

public class InventoryReceiptResponse
{
    public Guid Id { get; set; }

    public Guid ReliefHubId { get; set; }

    public Guid InventoryItemId { get; set; }

    public Guid DonationId { get; set; }

    public Guid DonationItemId { get; set; }

    public decimal ReceivedQuantity { get; set; }

    public string ReceiptOperationReference { get; set; } = string.Empty;

    public DateTime ReceivedAtUtc { get; set; }
}

public class InventoryAllocationResponse
{
    public Guid Id { get; set; }

    public Guid InventoryItemId { get; set; }

    public Guid ReliefRequestId { get; set; }

    public decimal AllocatedQuantity { get; set; }

    public InventoryAllocationStatus Status { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public class InventoryTransferResponse
{
    public Guid Id { get; set; }

    public Guid SourceReliefHubId { get; set; }

    public Guid DestinationReliefHubId { get; set; }

    public Guid SourceInventoryItemId { get; set; }

    public Guid? DestinationInventoryItemId { get; set; }

    public decimal TransferQuantity { get; set; }

    public InventoryTransferStatus Status { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? ReceivedAtUtc { get; set; }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
internal sealed class ReliefNotWhitespaceAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) =>
        value is not string text || !string.IsNullOrWhiteSpace(text);
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
internal sealed class NonEmptyGuidAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) =>
        value is null || value is Guid guid && guid != Guid.Empty;
}
