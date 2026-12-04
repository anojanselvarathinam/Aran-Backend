using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DonationStatusHistoryConfiguration : IEntityTypeConfiguration<DonationStatusHistory>
{
    public void Configure(EntityTypeBuilder<DonationStatusHistory> b)
    {
        b.ToTable("DonationStatusHistory", t => t.HasCheckConstraint("CK_DonationStatusHistory_Statuses", "\"NewStatus\" BETWEEN 0 AND 6 AND (\"PreviousStatus\" IS NULL OR \"PreviousStatus\" BETWEEN 0 AND 6)"));
        b.HasKey(x => x.Id).HasName("PK_DonationStatusHistory");
        b.Property(x => x.Id).HasColumnName(nameof(DonationStatusHistory.Id)).HasColumnType("uuid");
        b.Property(x => x.DonationId).HasColumnName(nameof(DonationStatusHistory.DonationId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.PreviousStatus).HasColumnName(nameof(DonationStatusHistory.PreviousStatus)).HasConversion<int?>();
        b.Property(x => x.NewStatus).HasColumnName(nameof(DonationStatusHistory.NewStatus)).HasConversion<int>().IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName(nameof(DonationStatusHistory.ActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Reason).HasColumnName(nameof(DonationStatusHistory.Reason)).HasMaxLength(1000);
        b.Property(x => x.TimestampUtc).HasColumnName(nameof(DonationStatusHistory.TimestampUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DonationStatusHistory_Users_ActorUserId");
        b.HasIndex(x => new { x.DonationId, x.TimestampUtc }).HasDatabaseName("IX_DonationStatusHistory_DonationId_TimestampUtc");
    }
}
