using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.Quotations;

public sealed class QuotationItemRequest
{
    [Required, StringLength(32, MinimumLength = 1)]
    public string? ItemType { get; init; }

    [Required, StringLength(500, MinimumLength = 1)]
    public string? Description { get; init; }

    [Range(typeof(decimal), "0.01", "9999999999.99")]
    public decimal AmountLkr { get; init; }
}

public sealed class CreateQuotationRequest
{
    [Required, MinLength(1), MaxLength(100)]
    public QuotationItemRequest[]? Items { get; init; }
}

public sealed class QuotationDecisionRequest
{
    [StringLength(1000, MinimumLength = 3)]
    public string? Reason { get; init; }
}

public sealed record QuotationItemResponse(Guid ItemId, string ItemType,
    string Description, decimal AmountLkr);

public sealed record QuotationResponse(Guid QuotationId, Guid BookingId, Guid JobId,
    Guid ProviderId, Guid CustomerUserId, string Status, decimal LabourTotalLkr,
    decimal MaterialsTotalLkr, decimal InspectionTotalLkr, decimal TravelTotalLkr,
    decimal CustomerTotalLkr, int Revision, DateTime SubmittedAtUtc,
    DateTime UpdatedAtUtc, DateTime? DecidedAtUtc, string? RejectionReason,
    QuotationItemResponse[] Items);
