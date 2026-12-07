using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
    public void Configure(EntityTypeBuilder<InventoryTransaction> b)
    {
        b.ToTable("InventoryTransactions", t =>
        {
            t.HasCheckConstraint("CK_InventoryTransactions_QuantitiesNonnegative", "\"Quantity\" > 0 AND \"AvailableQuantityBefore\" >= 0 AND \"ReservedQuantityBefore\" >= 0 AND \"DistributedQuantityBefore\" >= 0 AND \"AvailableQuantityAfter\" >= 0 AND \"ReservedQuantityAfter\" >= 0 AND \"DistributedQuantityAfter\" >= 0");
            t.HasCheckConstraint("CK_InventoryTransactions_Type", "\"Type\" BETWEEN 0 AND 6");
        });
        b.HasKey(x => x.Id).HasName("PK_InventoryTransactions");
        b.Property(x => x.Id).HasColumnName(nameof(InventoryTransaction.Id)).HasColumnType("uuid");
        b.Property(x => x.InventoryItemId).HasColumnName(nameof(InventoryTransaction.InventoryItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Type).HasColumnName(nameof(InventoryTransaction.Type)).HasConversion<int>().IsRequired();
        b.Property(x => x.Quantity).HasColumnName(nameof(InventoryTransaction.Quantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.AvailableQuantityBefore).HasColumnName(nameof(InventoryTransaction.AvailableQuantityBefore)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.ReservedQuantityBefore).HasColumnName(nameof(InventoryTransaction.ReservedQuantityBefore)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.DistributedQuantityBefore).HasColumnName(nameof(InventoryTransaction.DistributedQuantityBefore)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.AvailableQuantityAfter).HasColumnName(nameof(InventoryTransaction.AvailableQuantityAfter)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.ReservedQuantityAfter).HasColumnName(nameof(InventoryTransaction.ReservedQuantityAfter)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.DistributedQuantityAfter).HasColumnName(nameof(InventoryTransaction.DistributedQuantityAfter)).HasPrecision(57, 28).IsRequired();
        b.Property(x => x.RelatedOperationReference).HasColumnName(nameof(InventoryTransaction.RelatedOperationReference)).HasMaxLength(128).IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName(nameof(InventoryTransaction.ActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.TimestampUtc).HasColumnName(nameof(InventoryTransaction.TimestampUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => x.InventoryItemId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransactions_InventoryItems_InventoryItemId");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransactions_Users_ActorUserId");
        b.HasIndex(x => new { x.InventoryItemId, x.TimestampUtc }).HasDatabaseName("IX_InventoryTransactions_InventoryItemId_TimestampUtc");
        b.HasIndex(x => x.RelatedOperationReference).HasDatabaseName("IX_InventoryTransactions_RelatedOperationReference");
    }
}
