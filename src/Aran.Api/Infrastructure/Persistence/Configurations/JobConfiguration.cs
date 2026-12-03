using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> b)
    {
        b.ToTable("jobs", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_jobs_status", "status IN ('Pending','InProgress','AwaitingConfirmation','Disputed','Completed','Cancelled','Terminated')");
            t.HasCheckConstraint("ck_jobs_timestamps", "updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc) AND (admin_verified_at_utc IS NULL OR admin_verified_at_utc >= started_at_utc) AND (terminated_at_utc IS NULL OR terminated_at_utc >= started_at_utc)");
            t.HasCheckConstraint("ck_jobs_lifecycle", "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Disputed' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND ((confirmed_at_utc IS NOT NULL AND admin_verified_at_utc IS NULL AND admin_verified_by_user_id IS NULL) OR (confirmed_at_utc IS NULL AND admin_verified_at_utc IS NOT NULL AND admin_verified_by_user_id IS NOT NULL))) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Terminated' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NOT NULL AND terminated_by_user_id IS NOT NULL AND admin_verified_at_utc IS NULL)");
        });
        b.HasKey(x => x.JobId).HasName("pk_jobs");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.BookingId).HasColumnName("booking_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired().IsConcurrencyToken();
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.WorkCompletedAtUtc).HasColumnName("work_completed_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.CancelledAtUtc).HasColumnName("cancelled_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.TerminatedAtUtc).HasColumnName("terminated_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.TerminatedByUserId).HasColumnName("terminated_by_user_id");
        b.Property(x => x.AdminVerifiedAtUtc).HasColumnName("admin_verified_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.AdminVerifiedByUserId).HasColumnName("admin_verified_by_user_id");
        // The composite FK prevents a job reserving a different provider from its booking.
        b.HasOne(x => x.Booking).WithMany().HasForeignKey(x => new { x.BookingId, x.ProviderId })
            .HasPrincipalKey(x => new { x.BookingId, x.ProviderId }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.BookingId).IsUnique().HasDatabaseName("ux_jobs_booking");
        b.HasIndex(x => x.ProviderId).IsUnique()
            .HasFilter("status IN ('Pending','InProgress','AwaitingConfirmation','Disputed')")
            .HasDatabaseName("ux_jobs_one_active_provider");
        b.HasIndex(x => new { x.ProviderId, x.CreatedAtUtc, x.JobId }).HasDatabaseName("ix_jobs_provider_history");
    }
}

public sealed class JobStatusHistoryConfiguration : IEntityTypeConfiguration<JobStatusHistory>
{
    public void Configure(EntityTypeBuilder<JobStatusHistory> b)
    {
        b.ToTable("job_status_history", "nearfix", t =>
            t.HasCheckConstraint("ck_job_history_transition", "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status IN ('AwaitingConfirmation','Disputed')) OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed','Terminated')) OR (previous_status = 'Disputed' AND new_status IN ('InProgress','Completed','Terminated'))))"));
        b.HasKey(x => x.HistoryId).HasName("pk_job_status_history");
        b.Property(x => x.HistoryId).HasColumnName("history_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.PreviousStatus).HasColumnName("previous_status").HasMaxLength(24);
        b.Property(x => x.NewStatus).HasColumnName("new_status").HasMaxLength(24).IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.JobId, x.CreatedAtUtc, x.HistoryId }).HasDatabaseName("ix_job_status_history_job");
    }
}
