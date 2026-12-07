using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DonationItemConfiguration : IEntityTypeConfiguration<DonationItem>
{
    public void Configure(EntityTypeBuilder<DonationItem> b)
    {
        b.ToTable("DonationItems", t =>
        {
            t.HasCheckConstraint("CK_DonationItems_Quantity", "\"Quantity\" > 0 AND \"Quantity\" <= 1000000");
            t.HasCheckConstraint("CK_DonationItems_Category", "\"Category\" BETWEEN 0 AND 7");
        });
        b.HasKey(x => x.Id).HasName("PK_DonationItems");
        b.HasAlternateKey(x => new { x.DonationId, x.Id }).HasName("AK_DonationItems_DonationId_Id");
        b.Property(x => x.Id).HasColumnName(nameof(DonationItem.Id)).HasColumnType("uuid");
        b.Property(x => x.DonationId).HasColumnName(nameof(DonationItem.DonationId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Category).HasColumnName(nameof(DonationItem.Category)).HasConversion<int>().IsRequired();
        b.Property(x => x.Name).HasColumnName(nameof(DonationItem.Name)).HasMaxLength(120).IsRequired();
        b.Property(x => x.Quantity).HasColumnName(nameof(DonationItem.Quantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.UnitOfMeasurement).HasColumnName(nameof(DonationItem.UnitOfMeasurement)).HasMaxLength(40).IsRequired();
        b.Property(x => x.Description).HasColumnName(nameof(DonationItem.Description)).HasMaxLength(1000);
        b.HasIndex(x => x.DonationId).HasDatabaseName("IX_DonationItems_DonationId");
        b.HasIndex(x => new { x.DonationId, x.Category }).HasDatabaseName("IX_DonationItems_DonationId_Category");
    }
}
