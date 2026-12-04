using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryTransferConfiguration : IEntityTypeConfiguration<InventoryTransfer>
{
    public void Configure(EntityTypeBuilder<InventoryTransfer> b)
    {
        b.ToTable("InventoryTransfers", t =>
        {
            t.HasCheckConstraint("CK_InventoryTransfers_DifferentHubs", "\"SourceReliefHubId\" <> \"DestinationReliefHubId\"");
            t.HasCheckConstraint("CK_InventoryTransfers_Quantity", "\"TransferQuantity\" > 0 AND \"TransferQuantity\" <= 1000000");
            t.HasCheckConstraint("CK_InventoryTransfers_Status", "\"Status\" BETWEEN 0 AND 3");
            t.HasCheckConstraint("CK_InventoryTransfers_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\" AND (\"ReceivedAtUtc\" IS NULL OR \"ReceivedAtUtc\" >= \"CreatedAtUtc\")");
        });
        b.HasKey(x => x.Id).HasName("PK_InventoryTransfers");
        b.HasAlternateKey(x => new { x.Id, x.SourceReliefHubId, x.DestinationReliefHubId }).HasName("AK_InventoryTransfers_Id_Hubs");
        b.Property(x => x.Id).HasColumnName(nameof(InventoryTransfer.Id)).HasColumnType("uuid");
        b.Property(x => x.SourceReliefHubId).HasColumnName(nameof(InventoryTransfer.SourceReliefHubId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DestinationReliefHubId).HasColumnName(nameof(InventoryTransfer.DestinationReliefHubId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.SourceInventoryItemId).HasColumnName(nameof(InventoryTransfer.SourceInventoryItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DestinationInventoryItemId).HasColumnName(nameof(InventoryTransfer.DestinationInventoryItemId)).HasColumnType("uuid");
        b.Property(x => x.TransferQuantity).HasColumnName(nameof(InventoryTransfer.TransferQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.Status).HasColumnName(nameof(InventoryTransfer.Status)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.InitiatingActorUserId).HasColumnName(nameof(InventoryTransfer.InitiatingActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName(nameof(InventoryTransfer.CreatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(InventoryTransfer.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired().IsConcurrencyToken();
        b.Property(x => x.ReceivedAtUtc).HasColumnName(nameof(InventoryTransfer.ReceivedAtUtc)).HasColumnType("timestamp with time zone");
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.SourceReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransfers_SourceHub");
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.DestinationReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransfers_DestinationHub");
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.SourceReliefHubId, x.SourceInventoryItemId }).HasPrincipalKey(x => new { x.ReliefHubId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransfers_SourceHub_Item");
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.DestinationReliefHubId, x.DestinationInventoryItemId }).HasPrincipalKey(x => new { x.ReliefHubId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransfers_DestinationHub_Item");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.InitiatingActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryTransfers_Users_InitiatingActorUserId");
        b.HasIndex(x => new { x.SourceReliefHubId, x.Status }).HasDatabaseName("IX_InventoryTransfers_SourceHub_Status");
        b.HasIndex(x => new { x.DestinationReliefHubId, x.Status }).HasDatabaseName("IX_InventoryTransfers_DestinationHub_Status");
    }
}
