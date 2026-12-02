using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderInactivityReminderConfiguration : IEntityTypeConfiguration<ProviderInactivityReminder>
{
    public void Configure(EntityTypeBuilder<ProviderInactivityReminder> b)
    {
        b.ToTable("provider_inactivity_reminders", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_provider_reminder_status", "status IN ('Pending','Sending','Submitted','Failed','Uncertain')");
            t.HasCheckConstraint("ck_provider_reminder_attempts", "attempt_count BETWEEN 0 AND 3");
            t.HasCheckConstraint("ck_provider_reminder_submission", "(status = 'Submitted') = (submitted_at_utc IS NOT NULL) AND (submitted_at_utc IS NULL OR submitted_at_utc >= created_at_utc)");
            t.HasCheckConstraint("ck_provider_reminder_confirmation", "confirmed_at_utc IS NULL OR (submitted_at_utc IS NOT NULL AND confirmed_at_utc >= submitted_at_utc)");
        });
        b.HasKey(x => x.ReminderId);
        b.Property(x => x.ReminderId).HasColumnName("reminder_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.CycleId).HasColumnName("cycle_id");
        b.Property(x => x.OfflineSinceUtc).HasColumnName("offline_since_utc");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16);
        b.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        b.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        b.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc");
        b.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasIndex(x => new { x.ProviderId, x.CycleId }).IsUnique();
        b.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ProviderReminderAttemptConfiguration : IEntityTypeConfiguration<ProviderReminderAttempt>
{
    public void Configure(EntityTypeBuilder<ProviderReminderAttempt> b)
    {
        b.ToTable("provider_reminder_attempts", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_provider_attempt_number", "number BETWEEN 1 AND 3");
            t.HasCheckConstraint("ck_provider_attempt_status", "status IN ('Started','Submitted','Failed','Uncertain')");
            t.HasCheckConstraint("ck_provider_attempt_completion", "(status = 'Started') = (completed_at_utc IS NULL) AND (completed_at_utc IS NULL OR completed_at_utc >= started_at_utc)");
        });
        b.HasKey(x => x.AttemptId);
        b.Property(x => x.AttemptId).HasColumnName("attempt_id");
        b.Property(x => x.ReminderId).HasColumnName("reminder_id");
        b.Property(x => x.Number).HasColumnName("number");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16);
        b.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
        b.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        b.HasIndex(x => new { x.ReminderId, x.Number }).IsUnique();
        b.HasOne<ProviderInactivityReminder>().WithMany().HasForeignKey(x => x.ReminderId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ProviderReactivationRequestConfiguration : IEntityTypeConfiguration<ProviderReactivationRequest>
{
    public void Configure(EntityTypeBuilder<ProviderReactivationRequest> b)
    {
        b.ToTable("provider_reactivation_requests", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_provider_reactivation_status", "status IN ('Pending','Approved','Rejected')");
            t.HasCheckConstraint("ck_provider_reactivation_review", "(status = 'Pending' AND reviewed_at_utc IS NULL AND reviewed_by IS NULL) OR (status <> 'Pending' AND reviewed_at_utc IS NOT NULL AND reviewed_by IS NOT NULL AND reviewed_at_utc >= requested_at_utc)");
        });
        b.HasKey(x => x.RequestId);
        b.Property(x => x.RequestId).HasColumnName("request_id");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.CycleId).HasColumnName("cycle_id");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(16);
        b.Property(x => x.RequestedAtUtc).HasColumnName("requested_at_utc");
        b.Property(x => x.ReviewedAtUtc).HasColumnName("reviewed_at_utc");
        b.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
        b.Property(x => x.ReviewNotes).HasColumnName("review_notes").HasMaxLength(1000);
        b.HasIndex(x => x.ProviderId).IsUnique().HasFilter("status = 'Pending'");
        b.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
    }
}
