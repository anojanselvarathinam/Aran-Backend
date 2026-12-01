using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class JobFinancialAmountConfiguration : IEntityTypeConfiguration<JobFinancialAmount>
{
    public void Configure(EntityTypeBuilder<JobFinancialAmount> b)
    {
        b.ToTable("job_financial_amounts", "nearfix", t => t.HasCheckConstraint("ck_job_financial_labour", "CAST(labour_lkr AS numeric) > 0 AND labour_lkr <= 9999999999.99"));
        b.HasKey(x => x.JobId);
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.LabourLkr).HasColumnName("labour_lkr").HasPrecision(12, 2);
        b.Property(x => x.ApprovedByUserId).HasColumnName("approved_by_user_id");
        b.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.LabourPriceVersionId).HasColumnName("labour_price_version_id");
        b.HasOne(x => x.Job).WithOne().HasForeignKey<JobFinancialAmount>(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceLabourChargeVersion>().WithMany().HasForeignKey(x => x.LabourPriceVersionId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_job_financial_amounts_labour_price_version");
    }
}

public sealed class CommissionRateVersionConfiguration : IEntityTypeConfiguration<CommissionRateVersion>
{
    public void Configure(EntityTypeBuilder<CommissionRateVersion> b)
    {
        b.ToTable("commission_rate_versions", "nearfix", t => t.HasCheckConstraint("ck_commission_rates", "CAST(first_rate_percent AS numeric) BETWEEN 0 AND 100 AND CAST(second_rate_percent AS numeric) BETWEEN 0 AND 100 AND CAST(remaining_rate_percent AS numeric) BETWEEN 0 AND 100"));
        b.HasKey(x => x.VersionId);
        b.Property(x => x.VersionId).HasColumnName("version_id");
        b.Property(x => x.FirstRatePercent).HasColumnName("first_rate_percent").HasPrecision(5, 2);
        b.Property(x => x.SecondRatePercent).HasColumnName("second_rate_percent").HasPrecision(5, 2);
        b.Property(x => x.RemainingRatePercent).HasColumnName("remaining_rate_percent").HasPrecision(5, 2);
        b.Property(x => x.EffectiveAtUtc).HasColumnName("effective_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedByUserId).HasColumnName("updated_by_user_id");
        b.HasIndex(x => new { x.EffectiveAtUtc, x.VersionId });
    }
}

public sealed class JobPaymentConfiguration : IEntityTypeConfiguration<JobPayment>
{
    public void Configure(EntityTypeBuilder<JobPayment> b)
    {
        b.ToTable("job_payments", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_payment_method_status", "(method = 'Cash' AND status IN ('AwaitingCashConfirmation','Paid') AND NOT is_simulated) OR (method = 'Card' AND status IN ('Pending','Failed','Paid') AND is_simulated)");
            t.HasCheckConstraint("ck_payment_amounts", "CAST(labour_lkr AS numeric) > 0 AND CAST(transport_lkr AS numeric) >= 0 AND total_lkr = labour_lkr + transport_lkr AND CAST(commission_lkr AS numeric) >= 0 AND CAST(previous_commission_deducted_lkr AS numeric) >= 0 AND CAST(net_card_earnings_lkr AS numeric) >= 0");
            t.HasCheckConstraint("ck_payment_paid", "(status = 'Paid' AND paid_at_utc IS NOT NULL) OR (status <> 'Paid' AND paid_at_utc IS NULL AND CAST(commission_lkr AS numeric) = 0 AND CAST(previous_commission_deducted_lkr AS numeric) = 0 AND CAST(net_card_earnings_lkr AS numeric) = 0)");
        });
        b.HasKey(x => x.PaymentId);
        b.Property(x => x.PaymentId).HasColumnName("payment_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.CustomerUserId).HasColumnName("customer_user_id");
        b.Property(x => x.CommissionVersionId).HasColumnName("commission_version_id");
        b.Property(x => x.Method).HasColumnName("method").HasMaxLength(8);
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
        b.Property(x => x.IsSimulated).HasColumnName("is_simulated");
        foreach (var property in new[] { nameof(JobPayment.LabourLkr), nameof(JobPayment.TransportLkr), nameof(JobPayment.TotalLkr), nameof(JobPayment.CommissionLkr), nameof(JobPayment.PreviousCommissionDeductedLkr), nameof(JobPayment.NetCardEarningsLkr) })
            b.Property<decimal>(property).HasColumnName(System.Text.RegularExpressions.Regex.Replace(property, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant().Replace("_lkr", "_lkr")).HasPrecision(12, 2);
        b.Property(x => x.ConfirmedByUserId).HasColumnName("confirmed_by_user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CommissionRateVersion>().WithMany().HasForeignKey(x => x.CommissionVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.JobId).IsUnique().HasFilter("status <> 'Failed'");
        b.HasIndex(x => new { x.ProviderId, x.CreatedAtUtc, x.PaymentId });
    }
}

public sealed class CommissionAllocationConfiguration : IEntityTypeConfiguration<CommissionAllocation>
{
    public void Configure(EntityTypeBuilder<CommissionAllocation> b)
    {
        b.ToTable("commission_allocations", "nearfix", t => t.HasCheckConstraint("ck_allocation_positive", "amount_lkr > 0"));
        b.HasKey(x => x.AllocationId);
        b.Property(x => x.AllocationId).HasColumnName("allocation_id");
        b.Property(x => x.DebtPaymentId).HasColumnName("debt_payment_id");
        b.Property(x => x.CardPaymentId).HasColumnName("card_payment_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.AmountLkr).HasColumnName("amount_lkr").HasPrecision(12, 2);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne<JobPayment>().WithMany().HasForeignKey(x => x.DebtPaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JobPayment>().WithMany().HasForeignKey(x => x.CardPaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.CardPaymentId, x.DebtPaymentId }).IsUnique();
        b.HasIndex(x => new { x.ProviderId, x.DebtPaymentId });
    }
}
