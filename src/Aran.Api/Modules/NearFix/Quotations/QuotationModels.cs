using Aran.Api.Modules.NearFix.Bookings.Models;

namespace Aran.Api.Modules.NearFix.Quotations;

public static class QuotationStatuses
{
    public const string AwaitingApproval = "AwaitingApproval";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}

public static class QuotationItemTypes
{
    public const string Labour = "Labour";
    public const string Materials = "Materials";
    public const string Inspection = "Inspection";
    public const string Travel = "Travel";

    public static bool IsValid(string? value) =>
        value is Labour or Materials or Inspection or Travel;
}

public sealed class Quotation
{
    public Guid QuotationId { get; set; }
    public Guid BookingId { get; set; }
    public Guid JobId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid CustomerUserId { get; set; }
    public string Status { get; set; } = QuotationStatuses.AwaitingApproval;
    public decimal LabourTotalLkr { get; set; }
    public decimal MaterialsTotalLkr { get; set; }
    public decimal InspectionTotalLkr { get; set; }
    public decimal TravelTotalLkr { get; set; }
    public decimal CustomerTotalLkr { get; set; }
    public int Revision { get; set; } = 1;
    public Guid SubmittedByUserId { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? RejectionReason { get; set; }

    public Booking Booking { get; set; } = null!;
    public Job Job { get; set; } = null!;
    public ICollection<QuotationItem> Items { get; set; } = new List<QuotationItem>();
}

public sealed class QuotationItem
{
    public Guid ItemId { get; set; }
    public Guid QuotationId { get; set; }
    public string ItemType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal AmountLkr { get; set; }

    public Quotation Quotation { get; set; } = null!;
}
