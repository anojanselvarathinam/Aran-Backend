using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class AdminSessionConfiguration : IEntityTypeConfiguration<AdminSession>
{
    public void Configure(EntityTypeBuilder<AdminSession> builder)
    {
        builder.ToTable("admin_sessions", "public", table =>
        {
            table.HasCheckConstraint("admin_sessions_valid_lifetime", "absolute_expires_at_utc > created_at_utc");
            table.HasCheckConstraint("admin_sessions_valid_revocation", "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
            table.HasCheckConstraint("admin_sessions_valid_revocation_reason", "(revoked_at_utc IS NULL) = (revocation_reason IS NULL)");
        });
        builder.HasKey(x => x.SessionId).HasName("admin_sessions_pkey");
        builder.Property(x => x.SessionId).HasColumnName("session_id").HasColumnType("uuid");
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.LastActivityAtUtc).HasColumnName("last_activity_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.AbsoluteExpiresAtUtc).HasColumnName("absolute_expires_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.RevokedAtUtc).HasColumnName("revoked_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.RevocationReason).HasColumnName("revocation_reason").HasColumnType("text");
        builder.HasIndex(x => x.AbsoluteExpiresAtUtc).HasDatabaseName("ix_admin_sessions_absolute_expires_at_utc");
        builder.HasIndex(x => new { x.UserId, x.AbsoluteExpiresAtUtc, x.RevokedAtUtc }).HasDatabaseName("ix_admin_sessions_user_expiry_revocation");
        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("admin_sessions_user_fk");
    }
}
