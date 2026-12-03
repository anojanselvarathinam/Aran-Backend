using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class NearFixComplaintConfiguration : IEntityTypeConfiguration<NearFixComplaint>
{
    public void Configure(EntityTypeBuilder<NearFixComplaint> b)
    {
        b.ToTable("complaints", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_complaints_category", "category IN ('PaymentIssue','CommissionIssue','UserBehaviour','FraudReport','TechnicalIssue','AccountIssue','Other')");
            t.HasCheckConstraint("ck_complaints_status", "status IN ('Pending','UnderReview','Resolved','Rejected')");
            t.HasCheckConstraint("ck_complaints_role", "complainant_role IN ('Customer','Provider')");
            t.HasCheckConstraint("ck_complaints_description", "length(trim(description)) BETWEEN 3 AND 4000");
            t.HasCheckConstraint("ck_complaints_references", "(related_job_issue_id IS NULL AND related_rating_id IS NULL) OR (job_id IS NOT NULL AND NOT (related_job_issue_id IS NOT NULL AND related_rating_id IS NOT NULL))");
            t.HasCheckConstraint("ck_complaints_final_response", "(status IN ('Pending','UnderReview') AND final_response IS NULL) OR (status IN ('Resolved','Rejected') AND final_response IS NOT NULL AND length(trim(final_response)) BETWEEN 3 AND 2000)");
        });
        b.HasKey(x => x.ComplaintId);
        b.Property(x => x.ComplaintId).HasColumnName("complaint_id");
        b.Property(x => x.ComplainantUserId).HasColumnName("complainant_user_id");
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
        b.Property(x => x.ComplainantRole).HasColumnName("complainant_role").HasMaxLength(16).IsRequired();
        b.Property(x => x.Category).HasColumnName("category").HasMaxLength(32).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(4000).IsRequired();
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.RelatedJobIssueId).HasColumnName("related_job_issue_id");
        b.Property(x => x.RelatedRatingId).HasColumnName("related_rating_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        b.Property(x => x.FinalResponse).HasColumnName("final_response").HasMaxLength(2000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ComplainantUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JobIssue>().WithMany().HasForeignKey(x => x.RelatedJobIssueId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JobRating>().WithMany().HasForeignKey(x => x.RelatedRatingId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ComplainantUserId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.ComplainantUserId, x.CreatedAtUtc, x.ComplaintId });
        b.HasIndex(x => new { x.Status, x.Category, x.ComplainantRole, x.CreatedAtUtc });
    }
}

public sealed class NearFixComplaintHistoryConfiguration : IEntityTypeConfiguration<NearFixComplaintHistory>
{
    public void Configure(EntityTypeBuilder<NearFixComplaintHistory> b)
    {
        b.ToTable("complaint_history", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_complaint_history_status", "new_status IN ('Pending','UnderReview','Resolved','Rejected') AND (previous_status IS NULL OR previous_status IN ('Pending','UnderReview'))");
            t.HasCheckConstraint("ck_complaint_history_reason", "(new_status IN ('Pending','UnderReview') AND admin_reason IS NULL AND user_response IS NULL) OR (new_status IN ('Resolved','Rejected') AND admin_reason IS NOT NULL AND length(trim(admin_reason)) BETWEEN 3 AND 2000 AND user_response IS NOT NULL AND length(trim(user_response)) BETWEEN 3 AND 2000)");
        });
        b.HasKey(x => x.HistoryId);
        b.Property(x => x.HistoryId).HasColumnName("history_id");
        b.Property(x => x.ComplaintId).HasColumnName("complaint_id");
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.PreviousStatus).HasColumnName("previous_status").HasMaxLength(16);
        b.Property(x => x.NewStatus).HasColumnName("new_status").HasMaxLength(16).IsRequired();
        b.Property(x => x.AdminReason).HasColumnName("admin_reason").HasMaxLength(2000);
        b.Property(x => x.UserResponse).HasColumnName("user_response").HasMaxLength(2000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne<NearFixComplaint>().WithMany().HasForeignKey(x => x.ComplaintId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ComplaintId, x.CreatedAtUtc, x.HistoryId });
    }
}
