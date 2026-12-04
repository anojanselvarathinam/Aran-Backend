using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryAllocationConfiguration : IEntityTypeConfiguration<InventoryAllocation>
{
    public void Configure(EntityTypeBuilder<InventoryAllocation> b)
    {
        b.ToTable("InventoryAllocations", t =>
        {
            t.HasCheckConstraint("CK_InventoryAllocations_Quantity", "\"AllocatedQuantity\" > 0 AND \"AllocatedQuantity\" <= 1000000");
            t.HasCheckConstraint("CK_InventoryAllocations_Status", "\"Status\" BETWEEN 0 AND 3");
            t.HasCheckConstraint("CK_InventoryAllocations_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
        });
        b.HasKey(x => x.Id).HasName("PK_InventoryAllocations");
        b.HasAlternateKey(x => new { x.Id, x.InventoryItemId }).HasName("AK_InventoryAllocations_Id_InventoryItemId");
        b.Property(x => x.Id).HasColumnName(nameof(InventoryAllocation.Id)).HasColumnType("uuid");
        b.Property(x => x.InventoryItemId).HasColumnName(nameof(InventoryAllocation.InventoryItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ReliefRequestId).HasColumnName(nameof(InventoryAllocation.ReliefRequestId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.AllocatedQuantity).HasColumnName(nameof(InventoryAllocation.AllocatedQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.Status).HasColumnName(nameof(InventoryAllocation.Status)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.AllocatingActorUserId).HasColumnName(nameof(InventoryAllocation.AllocatingActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName(nameof(InventoryAllocation.CreatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(InventoryAllocation.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired().IsConcurrencyToken();
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => x.InventoryItemId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryAllocations_InventoryItems_InventoryItemId");
        b.HasOne<ReliefRequest>().WithMany().HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryAllocations_ReliefRequests_ReliefRequestId");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AllocatingActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryAllocations_Users_AllocatingActorUserId");
        b.HasIndex(x => new { x.InventoryItemId, x.Status }).HasDatabaseName("IX_InventoryAllocations_InventoryItemId_Status");
        b.HasIndex(x => new { x.ReliefRequestId, x.Status }).HasDatabaseName("IX_InventoryAllocations_ReliefRequestId_Status");
    }
}
