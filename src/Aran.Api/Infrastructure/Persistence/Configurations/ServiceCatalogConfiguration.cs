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
        });
        b.HasKey(x => x.ServiceId).HasName("pk_services");
        b.Property(x => x.ServiceId).HasColumnName("service_id");
        b.Property(x => x.CategoryId).HasColumnName("category_id");
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000);
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_services_category");
        b.HasIndex(x => new { x.CategoryId, x.IsActive, x.Name, x.ServiceId }).HasDatabaseName("ix_services_category_listing");
        b.HasIndex(x => new { x.IsActive, x.Name, x.ServiceId }).HasDatabaseName("ix_services_listing");
    }
}
