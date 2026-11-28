using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderConfiguration : IEntityTypeConfiguration<Provider>
{
    public void Configure(EntityTypeBuilder<Provider> builder)
    {
        builder.ToTable("providers", "nearfix", table =>
        {
            table.HasCheckConstraint("ck_providers_experience_years_nonnegative", "experience_years >= 0");
            table.HasCheckConstraint("ck_providers_latitude_range", "latitude IS NULL OR (latitude >= -90 AND latitude <= 90)");
            table.HasCheckConstraint("ck_providers_longitude_range", "longitude IS NULL OR (longitude >= -180 AND longitude <= 180)");
            table.HasCheckConstraint("ck_providers_coordinates_together", "(latitude IS NULL) = (longitude IS NULL)");
            table.HasCheckConstraint("ck_providers_service_radius_km", "service_radius_km IS NULL OR service_radius_km BETWEEN 1 AND 100");
            table.HasCheckConstraint("ck_providers_offline_cycle", "(offline_since_utc IS NULL) = (inactivity_cycle_id IS NULL) AND (NOT is_available OR offline_since_utc IS NULL)");
            table.HasCheckConstraint("ck_providers_deactivation_reason", "deactivation_reason IS NULL OR (NOT is_active AND deactivation_reason IN ('Inactivity', 'Administrative'))");
            table.HasCheckConstraint("ck_providers_verification_status", "verification_status IN ('Pending', 'Verified', 'Rejected')");
        });

        builder.HasKey(provider => provider.ProviderId)
            .HasName("pk_providers");

        builder.Property(provider => provider.ProviderId)
            .HasColumnName("provider_id")
            .HasColumnType("uuid");

        builder.Property(provider => provider.UserId)
            .HasColumnName("user_id")
            .HasColumnType("uuid")
            .IsRequired();

        // Users module is pending; UserId remains required and unique, without a fake FK.
        builder.HasIndex(provider => provider.UserId)
            .IsUnique()
            .HasDatabaseName("ux_providers_user_id");

        builder.Property(provider => provider.DisplayName)
            .HasColumnName("display_name")
            .HasColumnType("character varying(150)")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(provider => provider.Description)
            .HasColumnName("description")
            .HasColumnType("text");

        builder.Property(provider => provider.ExperienceYears)
            .HasColumnName("experience_years")
            .HasColumnType("integer")
            .IsRequired();

        builder.Property(provider => provider.Latitude)
            .HasColumnName("latitude")
            .HasColumnType("double precision");

        builder.Property(provider => provider.Longitude)
            .HasColumnName("longitude")
            .HasColumnType("double precision");

        builder.Property(provider => provider.ServiceRadiusKm)
            .HasColumnName("service_radius_km")
            .HasColumnType("integer");

        builder.Property(x => x.OfflineSinceUtc).HasColumnName("offline_since_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.InactivityCycleId).HasColumnName("inactivity_cycle_id").HasColumnType("uuid");
        builder.Property(x => x.DeactivationReason).HasColumnName("deactivation_reason").HasMaxLength(32);

        builder.Property(provider => provider.VerificationStatus)
            .HasColumnName("verification_status")
            .HasColumnType("character varying(20)")
            .HasMaxLength(20)
            .HasConversion<string>()
            .HasDefaultValue(ProviderVerificationStatus.Pending)
            .IsRequired();

        builder.Property(provider => provider.IsAvailable)
            .HasColumnName("is_available")
            .HasColumnType("boolean")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(provider => provider.IsActive)
            .HasColumnName("is_active")
            .HasColumnType("boolean")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(provider => provider.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP")
            .IsRequired();

        builder.Property(provider => provider.UpdatedAt)
            .HasColumnName("updated_at")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP")
            .IsRequired();

        builder.HasMany(provider => provider.Categories)
            .WithOne(mapping => mapping.Provider)
            .HasForeignKey(mapping => mapping.ProviderId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_provider_categories_providers_provider_id");
    }
}
