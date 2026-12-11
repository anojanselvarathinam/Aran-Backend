using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

internal static class ExternalLoginConfiguration
{
    internal static void Configure(ModelBuilder model)
    {
        var login = model.Entity<UserExternalLogin>();
        login.ToTable("user_external_logins", "public", t =>
            t.HasCheckConstraint("external_login_provider", "provider IN ('google', 'facebook')"));
        login.HasKey(x => x.ExternalLoginId);
        login.Property(x => x.ExternalLoginId).HasColumnName("external_login_id");
        login.Property(x => x.UserId).HasColumnName("user_id");
        login.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(20);
        login.Property(x => x.ProviderUserId).HasColumnName("provider_user_id").HasMaxLength(255);
        login.Property(x => x.Email).HasColumnName("email").HasMaxLength(320);
        login.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        login.Property(x => x.LastUsedAtUtc).HasColumnName("last_used_at_utc");
        login.HasIndex(x => new { x.Provider, x.ProviderUserId }).IsUnique();
        login.HasIndex(x => new { x.UserId, x.Provider }).IsUnique();
        login.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
