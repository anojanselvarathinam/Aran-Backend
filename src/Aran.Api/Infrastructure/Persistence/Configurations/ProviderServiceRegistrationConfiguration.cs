using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderServiceRegistrationConfiguration : IEntityTypeConfiguration<ProviderServiceRegistration>
{
    public void Configure(EntityTypeBuilder<ProviderServiceRegistration> b)
    {
        b.ToTable("provider_services", "nearfix", t =>
            t.HasCheckConstraint("ck_provider_services_timestamps", "updated_at >= created_at"));
        // One durable identity per pair, including deactivated registrations.
        b.HasKey(x => new { x.ProviderId, x.ServiceId }).HasName("pk_provider_services");
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.ServiceId).HasColumnName("service_id");
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Provider).WithMany().HasForeignKey(x => x.ProviderId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_provider_services_provider");
        b.HasOne(x => x.Service).WithMany().HasForeignKey(x => x.ServiceId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_provider_services_service");
        b.HasIndex(x => new { x.ServiceId, x.IsActive }).HasDatabaseName("ix_provider_services_service");
        b.HasIndex(x => new { x.ProviderId, x.IsActive }).HasDatabaseName("ix_provider_services_provider");
    }
}
