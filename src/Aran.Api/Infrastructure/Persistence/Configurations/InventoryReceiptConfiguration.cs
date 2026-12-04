using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryReceiptConfiguration : IEntityTypeConfiguration<InventoryReceipt>
{
    public void Configure(EntityTypeBuilder<InventoryReceipt> b)
    {
        b.ToTable("InventoryReceipts", t => t.HasCheckConstraint("CK_InventoryReceipts_Quantity", "\"ReceivedQuantity\" > 0 AND \"ReceivedQuantity\" <= 1000000"));
        b.HasKey(x => x.Id).HasName("PK_InventoryReceipts");
        b.Property(x => x.Id).HasColumnName(nameof(InventoryReceipt.Id)).HasColumnType("uuid");
        b.Property(x => x.ReliefHubId).HasColumnName(nameof(InventoryReceipt.ReliefHubId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.InventoryItemId).HasColumnName(nameof(InventoryReceipt.InventoryItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DonationId).HasColumnName(nameof(InventoryReceipt.DonationId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DonationItemId).HasColumnName(nameof(InventoryReceipt.DonationItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ReceivedQuantity).HasColumnName(nameof(InventoryReceipt.ReceivedQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.ReceivingActorUserId).HasColumnName(nameof(InventoryReceipt.ReceivingActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ReceiptOperationReference).HasColumnName(nameof(InventoryReceipt.ReceiptOperationReference)).HasMaxLength(128).IsRequired();
        b.Property(x => x.ReceiptOperationReferenceKey).HasColumnName(nameof(InventoryReceipt.ReceiptOperationReferenceKey)).HasColumnType("bytea").IsRequired();
        b.Property(x => x.Notes).HasColumnName(nameof(InventoryReceipt.Notes)).HasMaxLength(1000);
        b.Property(x => x.ReceivedAtUtc).HasColumnName(nameof(InventoryReceipt.ReceivedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.ReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryReceipts_ReliefHubs_ReliefHubId");
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.ReliefHubId, x.InventoryItemId }).HasPrincipalKey(x => new { x.ReliefHubId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryReceipts_Hub_InventoryItem");
        b.HasOne<Donation>().WithMany().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryReceipts_Donations_DonationId");
        b.HasOne<DonationItem>().WithMany().HasForeignKey(x => new { x.DonationId, x.DonationItemId }).HasPrincipalKey(x => new { x.DonationId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryReceipts_Donation_DonationItem");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReceivingActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_InventoryReceipts_Users_ReceivingActorUserId");
        b.HasIndex(x => x.ReliefHubId).HasDatabaseName("IX_InventoryReceipts_ReliefHubId");
        b.HasIndex(x => new { x.DonationId, x.DonationItemId }).HasDatabaseName("IX_InventoryReceipts_Donation_Item");
        b.HasIndex(x => x.ReceiptOperationReferenceKey).IsUnique().HasDatabaseName("UX_InventoryReceipts_OperationReferenceKey");
    }
}
