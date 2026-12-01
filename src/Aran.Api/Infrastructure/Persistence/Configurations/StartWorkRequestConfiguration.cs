using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class StartWorkRequestConfiguration : IEntityTypeConfiguration<StartWorkRequest>
{
    public void Configure(EntityTypeBuilder<StartWorkRequest> b)
    {
        b.ToTable("start_work_requests", "nearfix", t =>
            t.HasCheckConstraint("ck_start_work_request_status", "status IN ('Pending','Approved','Rejected','Expired','Cancelled')"));
        b.HasKey(x => x.RequestId).HasName("pk_start_work_requests");
        b.Property(x => x.RequestId).HasColumnName("request_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired().IsConcurrencyToken();
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ReminderAtUtc).HasColumnName("reminder_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ReminderSentAtUtc).HasColumnName("reminder_sent_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ResolvedByUserId).HasColumnName("resolved_by_user_id");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.JobId).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName("ux_start_work_requests_active_job");
        b.HasIndex(x => new { x.JobId, x.CreatedAtUtc }).HasDatabaseName("ix_start_work_requests_history");
    }
}

public sealed class StartWorkRequestHistoryConfiguration : IEntityTypeConfiguration<StartWorkRequestHistory>
{
    public void Configure(EntityTypeBuilder<StartWorkRequestHistory> b)
    {
        b.ToTable("start_work_request_history", "nearfix", t =>
            t.HasCheckConstraint("ck_start_work_history_status", "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status = 'Pending' AND new_status IN ('Approved','Rejected','Expired','Cancelled'))"));
        b.HasKey(x => x.HistoryId).HasName("pk_start_work_request_history");
        b.Property(x => x.HistoryId).HasColumnName("history_id");
        b.Property(x => x.RequestId).HasColumnName("request_id");
        b.Property(x => x.PreviousStatus).HasColumnName("previous_status").HasMaxLength(16);
        b.Property(x => x.NewStatus).HasColumnName("new_status").HasMaxLength(16).IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        b.HasOne(x => x.Request).WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.RequestId, x.CreatedAtUtc }).HasDatabaseName("ix_start_work_request_history_request");
    }
}
