using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class DonationConfiguration : IEntityTypeConfiguration<Donation>
{
    public void Configure(EntityTypeBuilder<Donation> b)
    {
        b.ToTable("Donations", t =>
        {
            t.HasCheckConstraint("CK_Donations_CoordinatesTogether", "(\"CollectionLatitude\" IS NULL) = (\"CollectionLongitude\" IS NULL)");
            t.HasCheckConstraint("CK_Donations_LatitudeRange", "\"CollectionLatitude\" IS NULL OR \"CollectionLatitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("CK_Donations_LongitudeRange", "\"CollectionLongitude\" IS NULL OR \"CollectionLongitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("CK_Donations_Status", "\"Status\" BETWEEN 0 AND 6");
            t.HasCheckConstraint("CK_Donations_DeliveryMethod", "\"DeliveryMethod\" BETWEEN 0 AND 1");
            t.HasCheckConstraint("CK_Donations_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
        });
        b.HasKey(x => x.Id).HasName("PK_Donations");
        b.Property(x => x.Id).HasColumnName(nameof(Donation.Id)).HasColumnType("uuid");
        b.Property(x => x.DonorUserId).HasColumnName(nameof(Donation.DonorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DonorName).HasColumnName(nameof(Donation.DonorName)).HasMaxLength(120).IsRequired();
        b.Property(x => x.DonorPhone).HasColumnName(nameof(Donation.DonorPhone)).HasMaxLength(32).IsRequired();
        b.Property(x => x.DonorEmail).HasColumnName(nameof(Donation.DonorEmail)).HasMaxLength(254);
        b.Property(x => x.CollectionAddress).HasColumnName(nameof(Donation.CollectionAddress)).HasMaxLength(500).IsRequired();
        b.Property(x => x.CollectionLatitude).HasColumnName(nameof(Donation.CollectionLatitude)).HasPrecision(31, 28);
        b.Property(x => x.CollectionLongitude).HasColumnName(nameof(Donation.CollectionLongitude)).HasPrecision(31, 28);
        b.Property(x => x.DeliveryMethod).HasColumnName(nameof(Donation.DeliveryMethod)).HasConversion<int>().IsRequired();
        b.Property(x => x.ReliefRequestId).HasColumnName(nameof(Donation.ReliefRequestId)).HasColumnType("uuid");
        b.Property(x => x.Status).HasColumnName(nameof(Donation.Status)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.ReviewReason).HasColumnName(nameof(Donation.ReviewReason)).HasMaxLength(1000);
        b.Property(x => x.CreatedAtUtc).HasColumnName(nameof(Donation.CreatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnName(nameof(Donation.UpdatedAtUtc)).HasColumnType("timestamp with time zone").IsRequired().IsConcurrencyToken();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.DonorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Donations_Users_DonorUserId");
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DonationItems_Donations_DonationId");
        b.HasMany(x => x.StatusHistory).WithOne().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_DonationStatusHistory_Donations_DonationId");
        b.HasOne<ReliefRequest>().WithMany().HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Donations_ReliefRequests_ReliefRequestId");
        b.HasIndex(x => x.ReliefRequestId).HasDatabaseName("IX_Donations_ReliefRequestId");
        b.HasIndex(x => x.DonorUserId).HasDatabaseName("IX_Donations_DonorUserId");
        b.HasIndex(x => x.Status).HasDatabaseName("IX_Donations_Status");
        b.HasIndex(x => new { x.DonorUserId, x.CreatedAtUtc }).HasDatabaseName("IX_Donations_DonorUserId_CreatedAtUtc");
    }
}
