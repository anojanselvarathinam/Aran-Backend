using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DeliveryConfirmationConfiguration : IEntityTypeConfiguration<DeliveryConfirmation>
{
    public void Configure(EntityTypeBuilder<DeliveryConfirmation> b)
    {
        b.ToTable("DeliveryConfirmations", t => t.HasCheckConstraint("CK_DeliveryConfirmations_Quantities", "\"ConfirmedReceivedQuantity\" >= 0 AND \"MissingQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" + \"MissingQuantity\" <= 1000000"));
        b.HasKey(x => x.Id).HasName("PK_DeliveryConfirmations");
        b.Property(x => x.Id).HasColumnName(nameof(DeliveryConfirmation.Id)).HasColumnType("uuid");
        b.Property(x => x.DeliveryId).HasColumnName(nameof(DeliveryConfirmation.DeliveryId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DeliveryItemId).HasColumnName(nameof(DeliveryConfirmation.DeliveryItemId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ConfirmedReceivedQuantity).HasColumnName(nameof(DeliveryConfirmation.ConfirmedReceivedQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.MissingQuantity).HasColumnName(nameof(DeliveryConfirmation.MissingQuantity)).HasPrecision(35, 28).IsRequired();
        b.Property(x => x.ConfirmingActorUserId).HasColumnName(nameof(DeliveryConfirmation.ConfirmingActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ConfirmationOperationReference).HasColumnName(nameof(DeliveryConfirmation.ConfirmationOperationReference)).HasMaxLength(128).IsRequired();
        b.Property(x => x.ConfirmationOperationReferenceKey).HasColumnName(nameof(DeliveryConfirmation.ConfirmationOperationReferenceKey)).HasColumnType("bytea").IsRequired();
        b.Property(x => x.DiscrepancyNotes).HasColumnName(nameof(DeliveryConfirmation.DiscrepancyNotes)).HasMaxLength(1000);
        b.Property(x => x.ConfirmedAtUtc).HasColumnName(nameof(DeliveryConfirmation.ConfirmedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<DeliveryItem>().WithMany().HasForeignKey(x => new { x.DeliveryId, x.DeliveryItemId }).HasPrincipalKey(x => new { x.DeliveryId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryConfirmations_DeliveryItems");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ConfirmingActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryConfirmations_Users_ConfirmingActorUserId");
        b.HasIndex(x => new { x.DeliveryId, x.ConfirmedAtUtc }).HasDatabaseName("IX_DeliveryConfirmations_DeliveryId_ConfirmedAtUtc");
        b.HasIndex(x => new { x.DeliveryId, x.ConfirmationOperationReferenceKey, x.DeliveryItemId }).IsUnique().HasDatabaseName("UX_DeliveryConfirmations_Delivery_Operation_Item");
    }
}
