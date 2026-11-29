using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> b)
    {
        b.ToTable("bookings", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_bookings_status", "status IN ('Pending','Accepted','Rejected','Cancelled','Expired')");
            t.HasCheckConstraint("ck_bookings_description", "length(trim(work_description)) BETWEEN 1 AND 2000");
            t.HasCheckConstraint("ck_bookings_latitude", "customer_latitude BETWEEN -90 AND 90");
            t.HasCheckConstraint("ck_bookings_longitude", "customer_longitude BETWEEN -180 AND 180");
            t.HasCheckConstraint("ck_bookings_timestamps", "updated_at_utc >= created_at_utc AND preferred_at_utc > created_at_utc");
            t.HasCheckConstraint("ck_bookings_lifecycle", "(status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL)");
        });
        b.HasKey(x => x.BookingId).HasName("pk_bookings");
        b.Property(x => x.BookingId).HasColumnName("booking_id");
        b.Property(x => x.CustomerUserId).HasColumnName("customer_user_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.ServiceId).HasColumnName("service_id");
        b.Property(x => x.WorkDescription).HasColumnName("work_description").HasMaxLength(2000).IsRequired();
        b.Property(x => x.CustomerLatitude).HasColumnName("customer_latitude");
        b.Property(x => x.CustomerLongitude).HasColumnName("customer_longitude");
        b.Property(x => x.PreferredAtUtc).HasColumnName("preferred_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.AcceptedAtUtc).HasColumnName("accepted_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.RejectedAtUtc).HasColumnName("rejected_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.CancelledAtUtc).HasColumnName("cancelled_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.ExpiredAtUtc).HasColumnName("expired_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Provider).WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Service).WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ProviderId, x.Status }).HasDatabaseName("ix_bookings_provider_status");
        b.HasIndex(x => new { x.CustomerUserId, x.CreatedAtUtc, x.BookingId }).HasDatabaseName("ix_bookings_customer_history");
        b.HasIndex(x => new { x.ProviderId, x.CreatedAtUtc, x.BookingId }).HasDatabaseName("ix_bookings_provider_history");
        b.HasIndex(x => x.ProviderId).IsUnique().HasFilter("status = 'Accepted'").HasDatabaseName("ux_bookings_one_active_provider");
    }
}

public sealed class BookingMessageConfiguration : IEntityTypeConfiguration<BookingMessage>
{
    public void Configure(EntityTypeBuilder<BookingMessage> b)
    {
        b.ToTable("booking_messages", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_booking_messages_content", "length(trim(content)) BETWEEN 1 AND 2000");
            t.HasCheckConstraint("ck_booking_messages_read", "is_read = (read_at_utc IS NOT NULL) AND (read_at_utc IS NULL OR read_at_utc >= created_at_utc)");
        });
        b.HasKey(x => x.MessageId).HasName("pk_booking_messages");
        b.Property(x => x.MessageId).HasColumnName("message_id");
        b.Property(x => x.BookingId).HasColumnName("booking_id");
        b.Property(x => x.SenderUserId).HasColumnName("sender_user_id");
        b.Property(x => x.Content).HasColumnName("content").HasMaxLength(2000).IsRequired();
        b.Property(x => x.IsRead).HasColumnName("is_read");
        b.Property(x => x.ReadAtUtc).HasColumnName("read_at_utc").HasColumnType("timestamp with time zone");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Sender).WithMany().HasForeignKey(x => x.SenderUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BookingId, x.CreatedAtUtc, x.MessageId }).HasDatabaseName("ix_booking_messages_history");
    }
}

public sealed class BookingStatusHistoryConfiguration : IEntityTypeConfiguration<BookingStatusHistory>
{
    public void Configure(EntityTypeBuilder<BookingStatusHistory> b)
    {
        b.ToTable("booking_status_history", "nearfix", t =>
            t.HasCheckConstraint("ck_booking_status_history_status", "new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired'))"));
        b.HasKey(x => x.HistoryId).HasName("pk_booking_status_history");
        b.Property(x => x.HistoryId).HasColumnName("history_id");
        b.Property(x => x.BookingId).HasColumnName("booking_id");
        b.Property(x => x.PreviousStatus).HasColumnName("previous_status").HasMaxLength(16);
        b.Property(x => x.NewStatus).HasColumnName("new_status").HasMaxLength(16).IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Booking).WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BookingId, x.CreatedAtUtc, x.HistoryId }).HasDatabaseName("ix_booking_status_history_booking");
    }
}
