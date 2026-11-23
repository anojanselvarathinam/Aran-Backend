using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderCategoryConfiguration : IEntityTypeConfiguration<ProviderCategory>
{
    public void Configure(EntityTypeBuilder<ProviderCategory> builder)
    {
        builder.ToTable("provider_categories", "nearfix");

        builder.HasKey(mapping => new { mapping.ProviderId, mapping.CategoryId })
            .HasName("pk_provider_categories");

        builder.Property(mapping => mapping.ProviderId)
            .HasColumnName("provider_id")
            .HasColumnType("uuid");

        builder.Property(mapping => mapping.CategoryId)
            .HasColumnName("category_id")
            .HasColumnType("uuid");

        builder.HasIndex(mapping => mapping.CategoryId)
            .HasDatabaseName("ix_provider_categories_category_id");

        builder.HasOne(mapping => mapping.ServiceCategory)
            .WithMany()
            .HasForeignKey(mapping => mapping.CategoryId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_provider_categories_service_categories_category_id");
    }
}
