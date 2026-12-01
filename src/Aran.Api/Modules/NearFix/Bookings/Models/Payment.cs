namespace Aran.Api.Modules.NearFix.Bookings.Models;

// A financial amount can only be supplied by a future, separately authorized workflow.
// Payment endpoints never write this record.
public sealed class JobFinancialAmount
{
    public Guid JobId { get; set; }
    public decimal LabourLkr { get; set; }
    public Guid ApprovedByUserId { get; set; }
    public DateTime ApprovedAtUtc { get; set; }
    public Guid? LabourPriceVersionId { get; set; }
    public Job Job { get; set; } = null!;
}

public sealed class CommissionRateVersion
{
    public Guid VersionId { get; set; }
    public decimal FirstRatePercent { get; set; }
    public decimal SecondRatePercent { get; set; }
    public decimal RemainingRatePercent { get; set; }
    public DateTime EffectiveAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

public sealed class JobPayment
{
    public Guid PaymentId { get; set; }
    public Guid JobId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid CustomerUserId { get; set; }
    public Guid CommissionVersionId { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsSimulated { get; set; }
    public decimal LabourLkr { get; set; }
    public decimal TransportLkr { get; set; }
    public decimal TotalLkr { get; set; }
    public decimal CommissionLkr { get; set; }
    public decimal PreviousCommissionDeductedLkr { get; set; }
    public decimal NetCardEarningsLkr { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public Job Job { get; set; } = null!;
}

// Each cash commission is a debt; allocations against it are immutable.
public sealed class CommissionAllocation
{
    public Guid AllocationId { get; set; }
    public Guid DebtPaymentId { get; set; }
    public Guid CardPaymentId { get; set; }
    public Guid ProviderId { get; set; }
    public decimal AmountLkr { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
