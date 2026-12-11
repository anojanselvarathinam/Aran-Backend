using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications", "public", table =>
        {
            table.HasCheckConstraint("ck_notifications_read_state", "(is_read = TRUE AND read_at IS NOT NULL) OR (is_read = FALSE AND read_at IS NULL)");
            table.HasCheckConstraint("ck_notifications_title_non_empty", "btrim(title) <> ''");
            table.HasCheckConstraint("ck_notifications_message_non_empty", "btrim(message) <> ''");
            table.HasCheckConstraint("ck_notifications_type_module", "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished','NearFixComplaintSubmitted','NearFixComplaintUnderReview','NearFixComplaintResolved','NearFixComplaintRejected','NearFixBookingResponseReminder','NearFixBookingNoResponse','NearFixJobFollowUp','NearFixCancellationRequested','NearFixCancellationApproved','NearFixCancellationRejected') AND module = 'NearFix')");
        });
        builder.HasKey(x => x.NotificationId).HasName("pk_notifications");
        builder.Property(x => x.NotificationId).HasColumnName("notification_id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        // Notifications belong to the recipient; they are not permanent audit history.
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_notifications_users_user_id");
        builder.Property(x => x.Module).HasColumnName("module").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(150).IsRequired();
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(500).IsRequired();
        builder.Property(x => x.NotificationType).HasColumnName("notification_type").HasConversion<string>().HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReferenceId).HasColumnName("reference_id").HasColumnType("uuid");
        builder.Property(x => x.EventId).HasColumnName("event_id").HasColumnType("uuid");
        builder.Property(x => x.IsRead).HasColumnName("is_read").HasColumnType("boolean").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.ReadAt).HasColumnName("read_at").HasColumnType("timestamp with time zone")
            .HasConversion(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP")
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc)).IsRequired();
        builder.HasIndex(x => new { x.UserId, x.CreatedAt, x.NotificationId }).IsDescending(false, true, true)
            .HasDatabaseName("ix_notifications_user_history");
        builder.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt, x.NotificationId }).IsDescending(false, false, true, true)
            .HasDatabaseName("ix_notifications_user_unread_history");
        builder.HasIndex(x => new { x.UserId, x.NotificationType, x.ReferenceId }).IsUnique()
            .HasFilter("reference_id IS NOT NULL AND event_id IS NULL AND notification_type LIKE 'NearFix%'")
            .HasDatabaseName("ux_notifications_nearfix_event");
        builder.HasIndex(x => new { x.UserId, x.NotificationType, x.EventId }).IsUnique()
            .HasFilter("event_id IS NOT NULL AND notification_type LIKE 'NearFix%'")
            .HasDatabaseName("ux_notifications_nearfix_attempt");
    }
}
