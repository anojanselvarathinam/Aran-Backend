using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class AdminSessionRefreshTokenConfiguration : IEntityTypeConfiguration<AdminSessionRefreshToken>
{
    public void Configure(EntityTypeBuilder<AdminSessionRefreshToken> builder)
    {
        builder.ToTable("admin_session_refresh_tokens", "public", table =>
            table.HasCheckConstraint("admin_session_refresh_tokens_valid_consumption", "consumed_at_utc IS NULL OR consumed_at_utc >= created_at_utc"));
        builder.HasKey(x => x.RefreshTokenId).HasName("admin_session_refresh_tokens_pkey");
        builder.Property(x => x.RefreshTokenId).HasColumnName("refresh_token_id").HasColumnType("uuid");
        builder.Property(x => x.SessionId).HasColumnName("session_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.TokenHash).HasColumnName("token_hash").HasColumnType("character(64)").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ConsumedAtUtc).HasColumnName("consumed_at_utc").HasColumnType("timestamp with time zone");
        builder.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_admin_session_refresh_tokens_token_hash");
        builder.HasIndex(x => new { x.SessionId, x.ConsumedAtUtc }).HasDatabaseName("ix_admin_session_refresh_tokens_session_consumed");
        builder.HasOne(x => x.Session).WithMany(x => x.RefreshTokens).HasForeignKey(x => x.SessionId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("admin_session_refresh_tokens_session_fk");
    }
}
