using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

internal static class MobileAuthenticationConfiguration
{
    internal static void Configure(ModelBuilder model)
    {
        var otp = model.Entity<PasswordRecoveryChallenge>();
        otp.ToTable("password_recovery_challenges", "public", t => {
            t.HasCheckConstraint("recovery_attempts_range", "failed_attempts BETWEEN 0 AND 5");
            t.HasCheckConstraint("recovery_hash_length", "length(otp_hash) = 32");
            t.HasCheckConstraint("recovery_valid_expiry", "expires_at_utc > created_at_utc");
        });
        otp.HasKey(x => x.UserId);
        otp.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        var reset = model.Entity<PasswordResetToken>();
        reset.ToTable("password_reset_tokens", "public", t => t.HasCheckConstraint("reset_valid_expiry", "expires_at_utc > created_at_utc"));
        reset.HasKey(x => x.TokenId);
        reset.HasIndex(x => x.TokenHash).IsUnique();
        reset.Property(x => x.TokenHash).HasMaxLength(64);
        reset.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        var sessions = model.Entity<MobileSession>();
        sessions.ToTable("mobile_sessions", "public", t => t.HasCheckConstraint("mobile_valid_expiry", "expires_at_utc > created_at_utc"));
        sessions.HasKey(x => x.SessionId);
        sessions.HasIndex(x => new { x.UserId, x.RevokedAtUtc });
        sessions.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        var refresh = model.Entity<MobileRefreshToken>();
        refresh.ToTable("mobile_refresh_tokens", "public");
        refresh.HasKey(x => x.TokenId);
        refresh.HasIndex(x => x.TokenHash).IsUnique();
        refresh.Property(x => x.TokenHash).HasMaxLength(64);
        refresh.HasOne<MobileSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        foreach (var type in new[] { typeof(PasswordRecoveryChallenge), typeof(PasswordResetToken), typeof(MobileSession), typeof(MobileRefreshToken) })
            foreach (var property in model.Entity(type).Metadata.GetProperties())
                property.SetColumnName(System.Text.RegularExpressions.Regex.Replace(property.Name, "(?<!^)([A-Z])", "_$1").ToLowerInvariant());
    }
}
