using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class EmailOtpChallengeConfiguration : IEntityTypeConfiguration<EmailOtpChallenge>
{
    public void Configure(EntityTypeBuilder<EmailOtpChallenge> builder)
    {
        builder.ToTable("email_otp_challenges", "public", table =>
        {
            table.HasCheckConstraint(
                "ck_email_otp_challenges_otp_hash_length",
                "octet_length(otp_hash) = 32");
            table.HasCheckConstraint(
                "ck_email_otp_challenges_failed_attempts_range",
                "failed_attempts BETWEEN 0 AND 5");
            table.HasCheckConstraint(
                "ck_email_otp_challenges_expiry_after_creation",
                "expires_at > created_at");
            table.HasCheckConstraint(
                "ck_email_otp_challenges_sent_at_after_creation",
                "sent_at IS NULL OR sent_at >= created_at");
            table.HasCheckConstraint(
                "ck_email_otp_challenges_consumed_at_after_creation",
                "consumed_at IS NULL OR consumed_at >= created_at");
        });

        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
        builder.Property(x => x.OtpHash).HasColumnName("otp_hash").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.FailedAttempts).HasColumnName("failed_attempts").HasColumnType("integer").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.ConsumedAt).HasColumnName("consumed_at").HasColumnType("timestamp with time zone");
        builder.HasOne(x => x.User)
            .WithOne()
            .HasForeignKey<EmailOtpChallenge>(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
