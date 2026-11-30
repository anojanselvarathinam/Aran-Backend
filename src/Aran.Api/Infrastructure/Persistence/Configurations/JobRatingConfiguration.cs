using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class JobRatingConfiguration : IEntityTypeConfiguration<JobRating>
{
    public void Configure(EntityTypeBuilder<JobRating> b)
    {
        b.ToTable("job_ratings", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_job_rating_stars", "stars BETWEEN 1 AND 5");
            t.HasCheckConstraint("ck_job_rating_direction", "direction IN ('CustomerToProvider','ProviderToCustomer')");
            t.HasCheckConstraint("ck_job_rating_moderation", "moderation_status IN ('Clear','Reported','Hidden')");
            t.HasCheckConstraint("ck_job_rating_distinct_users", "reviewer_user_id <> reviewed_user_id");
            t.HasCheckConstraint("ck_job_rating_text", "review_text IS NULL OR char_length(review_text) BETWEEN 1 AND 2000");
        });
        b.HasKey(x => x.RatingId);
        b.Property(x => x.RatingId).HasColumnName("rating_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.ReviewerUserId).HasColumnName("reviewer_user_id");
        b.Property(x => x.ReviewedUserId).HasColumnName("reviewed_user_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(32);
        b.Property(x => x.Stars).HasColumnName("stars");
        b.Property(x => x.ReviewText).HasColumnName("review_text").HasMaxLength(2000);
        b.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.PublishedAtUtc).HasColumnName("published_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ModerationStatus).HasColumnName("moderation_status").HasMaxLength(16);
        b.Property(x => x.ReportedAtUtc).HasColumnName("reported_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ReportedByUserId).HasColumnName("reported_by_user_id");
        b.Property(x => x.ReportReason).HasColumnName("report_reason").HasMaxLength(1000);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.JobId, x.Direction }).IsUnique();
        b.HasIndex(x => new { x.ProviderId, x.Direction, x.PublishedAtUtc, x.ModerationStatus });
        b.HasIndex(x => new { x.ReviewedUserId, x.Direction, x.PublishedAtUtc, x.ModerationStatus });
    }
}

public sealed class JobRatingModerationConfiguration : IEntityTypeConfiguration<JobRatingModeration>
{
    public void Configure(EntityTypeBuilder<JobRatingModeration> b)
    {
        b.ToTable("job_rating_moderation", "nearfix");
        b.HasKey(x => x.ModerationId);
        b.Property(x => x.ModerationId).HasColumnName("moderation_id");
        b.Property(x => x.RatingId).HasColumnName("rating_id");
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.PreviousStatus).HasColumnName("previous_status").HasMaxLength(16);
        b.Property(x => x.NewStatus).HasColumnName("new_status").HasMaxLength(16);
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Rating).WithMany().HasForeignKey(x => x.RatingId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.RatingId, x.CreatedAtUtc });
    }
}
