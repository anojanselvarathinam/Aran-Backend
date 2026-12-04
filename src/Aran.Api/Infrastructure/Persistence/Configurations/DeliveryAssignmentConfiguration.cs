using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DeliveryAssignmentConfiguration : IEntityTypeConfiguration<DeliveryAssignment>
{
    public void Configure(EntityTypeBuilder<DeliveryAssignment> b)
    {
        b.ToTable("DeliveryAssignments", t =>
        {
            t.HasCheckConstraint("CK_DeliveryAssignments_ActorType", "\"ActorType\" BETWEEN 0 AND 2");
            t.HasCheckConstraint("CK_DeliveryAssignments_Status", "\"Status\" BETWEEN 0 AND 3");
            t.HasCheckConstraint("CK_DeliveryAssignments_ResponseTime", "\"RespondedAtUtc\" IS NULL OR \"RespondedAtUtc\" >= \"AssignedAtUtc\"");
        });
        b.HasKey(x => x.Id).HasName("PK_DeliveryAssignments");
        b.Property(x => x.Id).HasColumnName(nameof(DeliveryAssignment.Id)).HasColumnType("uuid");
        b.Property(x => x.DeliveryId).HasColumnName(nameof(DeliveryAssignment.DeliveryId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.AssignedActorUserId).HasColumnName(nameof(DeliveryAssignment.AssignedActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ActorType).HasColumnName(nameof(DeliveryAssignment.ActorType)).HasConversion<int>().IsRequired();
        b.Property(x => x.AssignedByUserId).HasColumnName(nameof(DeliveryAssignment.AssignedByUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Status).HasColumnName(nameof(DeliveryAssignment.Status)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.AssignedAtUtc).HasColumnName(nameof(DeliveryAssignment.AssignedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.RespondedAtUtc).HasColumnName(nameof(DeliveryAssignment.RespondedAtUtc)).HasColumnType("timestamp with time zone");
        b.Property(x => x.RejectionReason).HasColumnName(nameof(DeliveryAssignment.RejectionReason)).HasMaxLength(1000);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryAssignments_AssignedUser");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryAssignments_AssignedByUser");
        b.HasIndex(x => new { x.DeliveryId, x.AssignedAtUtc }).HasDatabaseName("IX_DeliveryAssignments_DeliveryId_AssignedAtUtc");
        b.HasIndex(x => new { x.AssignedActorUserId, x.Status }).HasDatabaseName("IX_DeliveryAssignments_AssignedActor_Status");
        b.HasIndex(x => x.DeliveryId).IsUnique().HasFilter("\"Status\" IN (0, 1)").HasDatabaseName("UX_DeliveryAssignments_OneActivePerDelivery");
    }
}
