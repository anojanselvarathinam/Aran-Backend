using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Shelters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ReliefDeliveryConfiguration : IEntityTypeConfiguration<ReliefDelivery>
{
    public void Configure(EntityTypeBuilder<ReliefDelivery> b)
    {
        b.ToTable("ReliefDeliveries", t =>
        {
            t.HasCheckConstraint("CK_ReliefDeliveries_RouteType", "\"RouteType\" BETWEEN 0 AND 4");
            t.HasCheckConstraint("CK_ReliefDeliveries_Status", "\"Status\" BETWEEN 0 AND 8");
            t.HasCheckConstraint("CK_ReliefDeliveries_DifferentHubs", "\"SourceReliefHubId\" IS NULL OR \"DestinationReliefHubId\" IS NULL OR \"SourceReliefHubId\" <> \"DestinationReliefHubId\"");
            t.HasCheckConstraint("CK_ReliefDeliveries_TransferHubReferences", "\"InventoryTransferId\" IS NULL OR (\"SourceReliefHubId\" IS NOT NULL AND \"DestinationReliefHubId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_ReliefDeliveries_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\" AND (\"PickedUpAtUtc\" IS NULL OR \"PickedUpAtUtc\" >= \"CreatedAtUtc\") AND (\"CompletedAtUtc\" IS NULL OR \"CompletedAtUtc\" >= \"CreatedAtUtc\")");
        });
        b.HasKey(x => x.Id).HasName("PK_ReliefDeliveries");
        b.Property(x => x.Id).HasColumnName(nameof(ReliefDelivery.Id)).HasColumnType("uuid");
        b.Property(x => x.RouteType).HasColumnName(nameof(ReliefDelivery.RouteType)).HasConversion<int>().IsRequired();
        b.Property(x => x.DonationId).HasColumnName(nameof(ReliefDelivery.DonationId)).HasColumnType("uuid");
        b.Property(x => x.InventoryTransferId).HasColumnName(nameof(ReliefDelivery.InventoryTransferId)).HasColumnType("uuid");
        b.Property(x => x.ReliefRequestId).HasColumnName(nameof(ReliefDelivery.ReliefRequestId)).HasColumnType("uuid");
        b.Property(x => x.SourceReliefHubId).HasColumnName(nameof(ReliefDelivery.SourceReliefHubId)).HasColumnType("uuid");
        b.Property(x => x.DestinationReliefHubId).HasColumnName(nameof(ReliefDelivery.DestinationReliefHubId)).HasColumnType("uuid");
        b.Property(x => x.DestinationShelterId).HasColumnName(nameof(ReliefDelivery.DestinationShelterId)).HasColumnType("uuid");
        b.Property(x => x.Status).HasColumnName(nameof(ReliefDelivery.Status)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.CreatedByActorUserId).HasColumnName(nameof(ReliefDelivery.CreatedByActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName(nameof(ReliefDelivery.CreatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(ReliefDelivery.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired().IsConcurrencyToken();
        b.Property(x => x.PickedUpAtUtc).HasColumnName(nameof(ReliefDelivery.PickedUpAtUtc)).HasColumnType("timestamp with time zone");
        b.Property(x => x.CompletedAtUtc).HasColumnName(nameof(ReliefDelivery.CompletedAtUtc)).HasColumnType("timestamp with time zone");
        b.Property(x => x.PickupArrivedAtUtc).HasColumnName(nameof(ReliefDelivery.PickupArrivedAtUtc)).HasColumnType("timestamp with time zone");
        b.Property(x => x.DestinationArrivedAtUtc).HasColumnName(nameof(ReliefDelivery.DestinationArrivedAtUtc)).HasColumnType("timestamp with time zone");
        b.HasOne<Donation>().WithMany().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_Donations_DonationId");
        b.HasOne<InventoryTransfer>().WithMany().HasForeignKey(x => new { x.InventoryTransferId, x.SourceReliefHubId, x.DestinationReliefHubId }).HasPrincipalKey(x => new { x.Id, x.SourceReliefHubId, x.DestinationReliefHubId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_InventoryTransfer_Hubs");
        b.HasOne<ReliefRequest>().WithMany().HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_ReliefRequests_ReliefRequestId");
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.SourceReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_SourceReliefHub");
        b.HasOne<ReliefHub>().WithMany().HasForeignKey(x => x.DestinationReliefHubId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_DestinationReliefHub");
        b.HasOne<Shelter>().WithMany().HasForeignKey(x => x.DestinationShelterId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_DestinationShelter");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReliefDeliveries_Users_CreatedByActorUserId");
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.DeliveryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryItems_ReliefDeliveries_DeliveryId");
        b.HasMany(x => x.Assignments).WithOne().HasForeignKey(x => x.DeliveryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryAssignments_ReliefDeliveries_DeliveryId");
        b.HasMany(x => x.StatusHistory).WithOne().HasForeignKey(x => x.DeliveryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryStatusHistory_ReliefDeliveries_DeliveryId");
        b.HasMany(x => x.Confirmations).WithOne().HasForeignKey(x => x.DeliveryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryConfirmations_ReliefDeliveries_DeliveryId");
        b.HasIndex(x => x.DonationId).HasDatabaseName("IX_ReliefDeliveries_DonationId");
        b.HasIndex(x => x.InventoryTransferId).HasDatabaseName("IX_ReliefDeliveries_InventoryTransferId");
        b.HasIndex(x => x.ReliefRequestId).HasDatabaseName("IX_ReliefDeliveries_ReliefRequestId");
        b.HasIndex(x => new { x.DestinationReliefHubId, x.Status }).HasDatabaseName("IX_ReliefDeliveries_DestinationHub_Status");
        b.HasIndex(x => new { x.DestinationShelterId, x.Status }).HasDatabaseName("IX_ReliefDeliveries_DestinationShelter_Status");
        b.HasIndex(x => new { x.Status, x.CreatedAtUtc }).HasDatabaseName("IX_ReliefDeliveries_Status_CreatedAtUtc");
    }
}
