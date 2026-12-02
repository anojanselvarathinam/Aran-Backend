using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ArrivalReportConfiguration : IEntityTypeConfiguration<ArrivalReport>
{
    public void Configure(EntityTypeBuilder<ArrivalReport> b)
    {
        b.ToTable("arrival_reports", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_arrival_report_coordinates", "latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180");
            t.HasCheckConstraint("ck_arrival_report_decision", "(status = 'Pending' AND decided_by_user_id IS NULL AND decided_at_utc IS NULL AND dispute_reason IS NULL) OR (status = 'Confirmed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND dispute_reason IS NULL) OR (status = 'Disputed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND length(trim(dispute_reason)) BETWEEN 3 AND 1000)");
        });
        b.HasKey(x => x.ReportId);
        b.Property(x => x.ReportId).HasColumnName("report_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Latitude).HasColumnName("latitude");
        b.Property(x => x.Longitude).HasColumnName("longitude");
        b.Property(x => x.ReportedAtUtc).HasColumnName("reported_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired().IsConcurrencyToken();
        b.Property(x => x.DecidedByUserId).HasColumnName("decided_by_user_id");
        b.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.DisputeReason).HasColumnName("dispute_reason").HasMaxLength(1000);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.JobId).IsUnique();
    }
}

public sealed class CompletionReviewConfiguration : IEntityTypeConfiguration<CompletionReview>
{
    public void Configure(EntityTypeBuilder<CompletionReview> b)
    {
        b.ToTable("completion_reviews", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_completion_review_source", "source IN ('CustomerRejection','NoConfirmation') AND (source <> 'CustomerRejection' OR length(trim(customer_reason)) BETWEEN 3 AND 1000)");
            t.HasCheckConstraint("ck_completion_review_status", "(status = 'Open' AND reviewed_by_user_id IS NULL AND reviewed_at_utc IS NULL AND admin_note IS NULL) OR (status = 'Reviewed' AND reviewed_by_user_id IS NOT NULL AND reviewed_at_utc IS NOT NULL AND length(trim(admin_note)) BETWEEN 3 AND 2000)");
        });
        b.HasKey(x => x.ReviewId);
        b.Property(x => x.ReviewId).HasColumnName("review_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Source).HasColumnName("source").HasMaxLength(24).IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired().IsConcurrencyToken();
        b.Property(x => x.CustomerReason).HasColumnName("customer_reason").HasMaxLength(1000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
        b.Property(x => x.ReviewedAtUtc).HasColumnName("reviewed_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.AdminNote).HasColumnName("admin_note").HasMaxLength(2000);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.JobId, x.CreatedAtUtc });
    }
}
