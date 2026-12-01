using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceCatalogConfiguration : IEntityTypeConfiguration<ServiceCatalogEntry>
{
    public void Configure(EntityTypeBuilder<ServiceCatalogEntry> b)
    {
        b.ToTable("services", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_services_name", "length(trim(name)) BETWEEN 1 AND 150");
            t.HasCheckConstraint("ck_services_description", "description IS NULL OR length(description) <= 2000");
            t.HasCheckConstraint("ck_services_timestamps", "updated_at >= created_at");
            t.HasCheckConstraint("ck_services_fixed_labour_charge", "(fixed_labour_charge_lkr IS NULL AND labour_price_version_id IS NULL) OR (fixed_labour_charge_lkr > 0 AND fixed_labour_charge_lkr <= 9999999999.99 AND labour_price_version_id IS NOT NULL)");
        });
        b.HasKey(x => x.ServiceId).HasName("pk_services");
        b.Property(x => x.ServiceId).HasColumnName("service_id");
        b.Property(x => x.CategoryId).HasColumnName("category_id");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000);
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.Property(x => x.FixedLabourChargeLkr).HasColumnName("fixed_labour_charge_lkr").HasPrecision(12, 2);
        b.Property(x => x.LabourPriceVersionId).HasColumnName("labour_price_version_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_services_category");
        b.HasIndex(x => new { x.CategoryId, x.IsActive, x.Name, x.ServiceId }).HasDatabaseName("ix_services_category_listing");
        b.HasIndex(x => new { x.IsActive, x.Name, x.ServiceId }).HasDatabaseName("ix_services_listing");
    }
}

public sealed class ServiceLabourChargeVersionConfiguration : IEntityTypeConfiguration<ServiceLabourChargeVersion>
{
    public void Configure(EntityTypeBuilder<ServiceLabourChargeVersion> b)
    {
        b.ToTable("service_labour_charge_versions", "nearfix", t =>
            t.HasCheckConstraint("ck_service_labour_charge_versions_amount",
                "amount_lkr > 0 AND amount_lkr <= 9999999999.99"));
        b.HasKey(x => x.VersionId).HasName("pk_service_labour_charge_versions");
        b.Property(x => x.VersionId).HasColumnName("version_id");
        b.Property(x => x.ServiceId).HasColumnName("service_id");
        b.Property(x => x.AmountLkr).HasColumnName("amount_lkr").HasPrecision(12, 2);
        b.Property(x => x.ChangedByAdminUserId).HasColumnName("changed_by_admin_user_id");
        b.Property(x => x.EffectiveAtUtc).HasColumnName("effective_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne<ServiceCatalogEntry>().WithMany().HasForeignKey(x => x.ServiceId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_service_labour_charge_versions_service");
        b.HasIndex(x => new { x.ServiceId, x.EffectiveAtUtc, x.VersionId })
            .IsDescending(false, true, true).HasDatabaseName("ix_service_labour_charge_versions_history");
    }
}
