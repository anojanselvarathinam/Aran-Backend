using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ReliefHubConfiguration : IEntityTypeConfiguration<ReliefHub>
{
    public void Configure(EntityTypeBuilder<ReliefHub> b)
    {
        b.ToTable("ReliefHubs", t =>
        {
            t.HasCheckConstraint("CK_ReliefHubs_CoordinatesTogether", "(\"Latitude\" IS NULL) = (\"Longitude\" IS NULL)");
            t.HasCheckConstraint("CK_ReliefHubs_LatitudeRange", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("CK_ReliefHubs_LongitudeRange", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("CK_ReliefHubs_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
        });
        b.HasKey(x => x.Id).HasName("PK_ReliefHubs");
        b.Property(x => x.Id).HasColumnName(nameof(ReliefHub.Id)).HasColumnType("uuid");
        b.Property(x => x.Name).HasColumnName(nameof(ReliefHub.Name)).HasMaxLength(120).IsRequired();
        b.Property(x => x.Address).HasColumnName(nameof(ReliefHub.Address)).HasMaxLength(500).IsRequired();
        b.Property(x => x.District).HasColumnName(nameof(ReliefHub.District)).HasMaxLength(100).IsRequired();
        b.Property(x => x.Latitude).HasColumnName(nameof(ReliefHub.Latitude)).HasPrecision(31, 28);
        b.Property(x => x.Longitude).HasColumnName(nameof(ReliefHub.Longitude)).HasPrecision(31, 28);
        b.Property(x => x.ContactName).HasColumnName(nameof(ReliefHub.ContactName)).HasMaxLength(120);
        b.Property(x => x.ContactPhone).HasColumnName(nameof(ReliefHub.ContactPhone)).HasMaxLength(32);
        b.Property(x => x.ContactEmail).HasColumnName(nameof(ReliefHub.ContactEmail)).HasMaxLength(254);
        b.Property(x => x.IsActive).HasColumnName(nameof(ReliefHub.IsActive)).IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName(nameof(ReliefHub.CreatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(ReliefHub.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired().IsConcurrencyToken();
        b.HasIndex(x => new { x.IsActive, x.District }).HasDatabaseName("IX_ReliefHubs_IsActive_District");
    }
}
