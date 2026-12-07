using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DeliveryStatusHistoryConfiguration : IEntityTypeConfiguration<DeliveryStatusHistory>
{
    public void Configure(EntityTypeBuilder<DeliveryStatusHistory> b)
    {
        b.ToTable("DeliveryStatusHistory", t => t.HasCheckConstraint("CK_DeliveryStatusHistory_Statuses", "\"NewStatus\" BETWEEN 0 AND 8 AND (\"PreviousStatus\" IS NULL OR \"PreviousStatus\" BETWEEN 0 AND 8)"));
        b.HasKey(x => x.Id).HasName("PK_DeliveryStatusHistory");
        b.Property(x => x.Id).HasColumnName(nameof(DeliveryStatusHistory.Id)).HasColumnType("uuid");
        b.Property(x => x.DeliveryId).HasColumnName(nameof(DeliveryStatusHistory.DeliveryId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.PreviousStatus).HasColumnName(nameof(DeliveryStatusHistory.PreviousStatus)).HasConversion<int?>();
        b.Property(x => x.NewStatus).HasColumnName(nameof(DeliveryStatusHistory.NewStatus)).HasConversion<int>().IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName(nameof(DeliveryStatusHistory.ActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Reason).HasColumnName(nameof(DeliveryStatusHistory.Reason)).HasMaxLength(1000);
        b.Property(x => x.TimestampUtc).HasColumnName(nameof(DeliveryStatusHistory.TimestampUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DeliveryStatusHistory_Users_ActorUserId");
        b.HasIndex(x => new { x.DeliveryId, x.TimestampUtc }).HasDatabaseName("IX_DeliveryStatusHistory_DeliveryId_TimestampUtc");
    }
}
