using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RegistrationOtpChallengeConfiguration : IEntityTypeConfiguration<RegistrationOtpChallenge>
{
    public void Configure(EntityTypeBuilder<RegistrationOtpChallenge> builder)
    {
        builder.ToTable("registration_otp_challenges", "public", table =>
        {
            table.HasCheckConstraint("registration_otp_hash_length", "octet_length(otp_hash) = 32");
            table.HasCheckConstraint("registration_otp_attempts_range", "failed_attempts BETWEEN 0 AND 5");
            table.HasCheckConstraint("registration_otp_valid_expiry", "expires_at > created_at");
        });
        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
        builder.Property(x => x.OtpHash).HasColumnName("otp_hash").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone");
        builder.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamp with time zone");
        builder.Property(x => x.FailedAttempts).HasColumnName("failed_attempts").HasColumnType("integer");
        builder.Property(x => x.ConsumedAt).HasColumnName("consumed_at").HasColumnType("timestamp with time zone");
        builder.HasOne(x => x.User).WithOne().HasForeignKey<RegistrationOtpChallenge>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
