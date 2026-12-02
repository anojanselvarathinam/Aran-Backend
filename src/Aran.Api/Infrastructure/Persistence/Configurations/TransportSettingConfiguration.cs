using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class TransportSettingConfiguration : IEntityTypeConfiguration<TransportSetting>
{
    public void Configure(EntityTypeBuilder<TransportSetting> b)
    {
        b.ToTable("transport_settings", "nearfix", t =>
            t.HasCheckConstraint("ck_transport_settings_rate", "rate_lkr_per_km >= 0"));
        b.HasKey(x => x.SettingId).HasName("pk_transport_settings");
        b.Property(x => x.SettingId).HasColumnName("setting_id");
        b.Property(x => x.RateLkrPerKm).HasColumnName("rate_lkr_per_km").HasPrecision(12, 2);
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.UpdatedByUserId).HasColumnName("updated_by_user_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
    }
}
