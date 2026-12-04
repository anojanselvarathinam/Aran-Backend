using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> b)
    {
        b.ToTable("InventoryItems", t =>
        {
            t.HasCheckConstraint("CK_InventoryItems_NonnegativeBalances", "\"AvailableQuantity\" >= 0 AND \"ReservedQuantity\" >= 0 AND \"DistributedQuantity\" >= 0");
            t.HasCheckConstraint("CK_InventoryItems_Category", "\"Category\" BETWEEN 0 AND 7");
        });
        b.HasKey(x => x.Id).HasName("PK_InventoryItems");
        b.HasAlternateKey(x => new { x.ReliefHubId, x.Id }).HasName("AK_InventoryItems_ReliefHubId_Id");
        b.Property(x => x.Id).HasColumnName(nameof(InventoryItem.Id)).HasColumnType("uuid");
        b.Property(x => x.ReliefHubId).HasColumnName(nameof(InventoryItem.ReliefHubId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Name).HasColumnName(nameof(InventoryItem.Name)).HasMaxLength(120).IsRequired();
        b.Property(x => x.Category).HasColumnName(nameof(InventoryItem.Category)).HasConversion<int>().IsRequired();
        b.Property(x => x.UnitOfMeasurement).HasColumnName(nameof(InventoryItem.UnitOfMeasurement)).HasMaxLength(40).IsRequired();
        b.Property(x => x.AvailableQuantity).HasColumnName(nameof(InventoryItem.AvailableQuantity)).HasPrecision(57, 28).IsRequired().IsConcurrencyToken();
        b.Property(x => x.ReservedQuantity).HasColumnName(nameof(InventoryItem.ReservedQuantity)).HasPrecision(57, 28).IsRequired().IsConcurrencyToken();
        b.Property(x => x.DistributedQuantity).HasColumnName(nameof(InventoryItem.DistributedQuantity)).HasPrecision(57, 28).IsRequired().IsConcurrencyToken();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(InventoryItem.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.ReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryItems_ReliefHubs_ReliefHubId");
        b.HasIndex(x => x.ReliefHubId).HasDatabaseName("IX_InventoryItems_ReliefHubId");
        b.HasIndex(x => new { x.ReliefHubId, x.Category, x.Name, x.UnitOfMeasurement }).HasDatabaseName("IX_InventoryItems_Hub_Category_Name_Unit");
    }
}
