using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

internal static class GuestConfiguration
{
    internal static void Configure(ModelBuilder model)
    {
        var guest = model.Entity<GuestAccount>();
        guest.ToTable("guest_accounts", "public", t => {
            t.HasCheckConstraint("guest_quota_range", "used_requests BETWEEN 0 AND 3");
            t.HasCheckConstraint("guest_conversion_pair", "(converted_user_id IS NULL) = (converted_at_utc IS NULL)");
        });
        guest.HasKey(x => x.GuestId);
        guest.Property(x => x.AgreementVersion).HasMaxLength(32);
        guest.Property(x => x.Version).IsConcurrencyToken();
        guest.HasOne<User>().WithMany().HasForeignKey(x => x.ConvertedUserId).OnDelete(DeleteBehavior.Restrict);
        guest.HasIndex(x => x.ConvertedUserId).HasDatabaseName("ix_guest_accounts_converted_user");
        var session = model.Entity<GuestSession>();
        session.ToTable("guest_sessions", "public", t => t.HasCheckConstraint("guest_session_expiry", "expires_at_utc > created_at_utc"));
        session.HasKey(x => x.SessionId);
        session.Property(x => x.TokenHash).HasMaxLength(64);
        session.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_guest_sessions_token_hash");
        session.HasIndex(x => x.GuestId).HasDatabaseName("ix_guest_sessions_guest");
        session.HasIndex(x => x.ExpiresAtUtc).HasDatabaseName("ix_guest_sessions_expiry");
        session.HasOne<GuestAccount>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Cascade);
        var usage = model.Entity<GuestRequestUsage>();
        usage.ToTable("guest_request_usage", "public");
        usage.HasKey(x => x.UsageId);
        usage.Property(x => x.IdempotencyKey).HasMaxLength(128);
        usage.Property(x => x.RequestHash).HasMaxLength(64);
        usage.Property(x => x.Feature).HasMaxLength(64);
        usage.Property(x => x.AcceptedReference).HasMaxLength(128);
        usage.HasIndex(x => new { x.GuestId, x.IdempotencyKey }).IsUnique().HasDatabaseName("ux_guest_usage_idempotency");
        usage.HasOne<GuestAccount>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Cascade);
        var location = model.Entity<GuestLocation>();
        location.ToTable("guest_locations", "public", t => {
            t.HasCheckConstraint("guest_location_coordinates", "latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180 AND accuracy_meters >= 0 AND accuracy_meters <= 100000");
        });
        location.HasKey(x => x.LocationId);
        location.HasIndex(x => new { x.GuestId, x.RequestReference }).IsUnique().HasDatabaseName("ux_guest_locations_request");
        location.HasOne<GuestAccount>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Cascade);
        foreach (var type in new[] { typeof(GuestAccount), typeof(GuestSession), typeof(GuestRequestUsage), typeof(GuestLocation) })
            foreach (var property in model.Entity(type).Metadata.GetProperties())
                property.SetColumnName(System.Text.RegularExpressions.Regex.Replace(property.Name, "(?<!^)([A-Z])", "_$1").ToLowerInvariant());
    }
}
