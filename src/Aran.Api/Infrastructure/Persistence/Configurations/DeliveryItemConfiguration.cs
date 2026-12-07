using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DeliveryItemConfiguration : IEntityTypeConfiguration<DeliveryItem>
{
    public void Configure(EntityTypeBuilder<DeliveryItem> b)
    {
        b.ToTable("DeliveryItems", t =>
        {
            t.HasCheckConstraint("CK_DeliveryItems_Quantities", "\"PlannedQuantity\" > 0 AND \"PlannedQuantity\" <= 1000000 AND \"PickedUpQuantity\" >= 0 AND \"PickedUpQuantity\" <= \"PlannedQuantity\" AND \"ConfirmedReceivedQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" <= \"PickedUpQuantity\"");
            t.HasCheckConstraint("CK_DeliveryItems_Category", "\"Category\" BETWEEN 0 AND 7");
            t.HasCheckConstraint("CK_DeliveryItems_AllocationItemTogether", "\"InventoryAllocationId\" IS NULL OR \"InventoryItemId\" IS NOT NULL");
        });
        b.HasKey(x => x.Id).HasName("PK_DeliveryItems");
        b.HasAlternateKey(x => new { x.DeliveryId, x.Id }).HasName("AK_DeliveryItems_DeliveryId_Id");
        b.Property(x => x.Id).HasColumnName(nameof(DeliveryItem.Id)).HasColumnType("uuid");
        b.Property(x => x.DeliveryId).HasColumnName(nameof(DeliveryItem.DeliveryId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DonationItemId).HasColumnName(nameof(DeliveryItem.DonationItemId)).HasColumnType("uuid");
        b.Property(x => x.InventoryItemId).HasColumnName(nameof(DeliveryItem.InventoryItemId)).HasColumnType("uuid");
        b.Property(x => x.InventoryAllocationId).HasColumnName(nameof(DeliveryItem.InventoryAllocationId)).HasColumnType("uuid");
        b.Property(x => x.Name).HasColumnName(nameof(DeliveryItem.Name)).HasMaxLength(120).IsRequired();
        b.Property(x => x.Category).HasColumnName(nameof(DeliveryItem.Category)).HasConversion<int>().IsRequired();
        b.Property(x => x.UnitOfMeasurement).HasColumnName(nameof(DeliveryItem.UnitOfMeasurement)).HasMaxLength(40).IsRequired();
        b.Property(x => x.PlannedQuantity).HasColumnName(nameof(DeliveryItem.PlannedQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.PickedUpQuantity).HasColumnName(nameof(DeliveryItem.PickedUpQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.ConfirmedReceivedQuantity).HasColumnName(nameof(DeliveryItem.ConfirmedReceivedQuantity)).HasPrecision(35, 28).IsRequired();
        b.HasOne<DonationItem>().WithMany().HasForeignKey(x => x.DonationItemId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryItems_DonationItems_DonationItemId");
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => x.InventoryItemId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryItems_InventoryItems_InventoryItemId");
        b.HasOne<InventoryAllocation>().WithMany().HasForeignKey(x => new { x.InventoryAllocationId, x.InventoryItemId }).HasPrincipalKey(x => new { x.Id, x.InventoryItemId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryItems_InventoryAllocation_Item");
        b.HasIndex(x => x.DeliveryId).HasDatabaseName("IX_DeliveryItems_DeliveryId");
        b.HasIndex(x => x.DonationItemId).HasDatabaseName("IX_DeliveryItems_DonationItemId");
        b.HasIndex(x => x.InventoryItemId).HasDatabaseName("IX_DeliveryItems_InventoryItemId");
        b.HasIndex(x => x.InventoryAllocationId).HasDatabaseName("IX_DeliveryItems_InventoryAllocationId");
    }
}
