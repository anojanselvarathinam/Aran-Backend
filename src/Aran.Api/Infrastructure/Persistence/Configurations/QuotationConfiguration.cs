using Aran.Api.Modules.NearFix.Quotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class QuotationConfiguration : IEntityTypeConfiguration<Quotation>
{
    public void Configure(EntityTypeBuilder<Quotation> b)
    {
        b.ToTable("quotations", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_quotations_status",
                "status IN ('AwaitingApproval','Approved','Rejected')");
            t.HasCheckConstraint("ck_quotations_totals",
                "labour_total_lkr >= 0 AND materials_total_lkr >= 0 AND inspection_total_lkr >= 0 AND travel_total_lkr >= 0 AND customer_total_lkr >= 0");
            t.HasCheckConstraint("ck_quotations_lifecycle",
                "(status = 'AwaitingApproval' AND decided_by_user_id IS NULL AND decided_at_utc IS NULL AND rejection_reason IS NULL) OR (status = 'Approved' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND rejection_reason IS NULL) OR (status = 'Rejected' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND length(trim(rejection_reason)) BETWEEN 3 AND 1000)");
        });
        b.HasKey(x => x.QuotationId).HasName("pk_quotations");
        b.Property(x => x.QuotationId).HasColumnName("quotation_id");
        b.Property(x => x.BookingId).HasColumnName("booking_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.CustomerUserId).HasColumnName("customer_user_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        b.Property(x => x.LabourTotalLkr).HasColumnName("labour_total_lkr").HasPrecision(12, 2);
        b.Property(x => x.MaterialsTotalLkr).HasColumnName("materials_total_lkr").HasPrecision(12, 2);
        b.Property(x => x.InspectionTotalLkr).HasColumnName("inspection_total_lkr").HasPrecision(12, 2);
        b.Property(x => x.TravelTotalLkr).HasColumnName("travel_total_lkr").HasPrecision(12, 2);
        b.Property(x => x.CustomerTotalLkr).HasColumnName("customer_total_lkr").HasPrecision(12, 2);
        b.Property(x => x.Revision).HasColumnName("revision");
        b.Property(x => x.SubmittedByUserId).HasColumnName("submitted_by_user_id");
        b.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.DecidedByUserId).HasColumnName("decided_by_user_id");
        b.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.RejectionReason).HasColumnName("rejection_reason").HasMaxLength(1000);

        b.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.BookingId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_quotations_booking");
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_quotations_job");
        b.HasIndex(x => x.BookingId).IsUnique().HasDatabaseName("ux_quotations_booking");
        b.HasIndex(x => new { x.ProviderId, x.Status }).HasDatabaseName("ix_quotations_provider_status");
        b.HasIndex(x => new { x.CustomerUserId, x.Status }).HasDatabaseName("ix_quotations_customer_status");
    }
}

public sealed class QuotationItemConfiguration : IEntityTypeConfiguration<QuotationItem>
{
    public void Configure(EntityTypeBuilder<QuotationItem> b)
    {
        b.ToTable("quotation_items", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_quotation_items_type",
                "item_type IN ('Labour','Materials','Inspection','Travel')");
            t.HasCheckConstraint("ck_quotation_items_amount",
                "amount_lkr > 0 AND amount_lkr <= 9999999999.99");
            t.HasCheckConstraint("ck_quotation_items_description",
                "length(trim(description)) BETWEEN 1 AND 500");
        });
        b.HasKey(x => x.ItemId).HasName("pk_quotation_items");
        b.Property(x => x.ItemId).HasColumnName("item_id");
        b.Property(x => x.QuotationId).HasColumnName("quotation_id");
        b.Property(x => x.ItemType).HasColumnName("item_type").HasMaxLength(32).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(500).IsRequired();
        b.Property(x => x.AmountLkr).HasColumnName("amount_lkr").HasPrecision(12, 2);
        b.HasOne(x => x.Quotation).WithMany(x => x.Items).HasForeignKey(x => x.QuotationId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_quotation_items_quotation");
        b.HasIndex(x => x.QuotationId).HasDatabaseName("ix_quotation_items_quotation");
    }
}
