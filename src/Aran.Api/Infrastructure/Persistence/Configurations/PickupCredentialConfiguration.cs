using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class PickupCredentialConfiguration : IEntityTypeConfiguration<PickupCredential>
{
    public void Configure(EntityTypeBuilder<PickupCredential> b)
    {
        b.ToTable("PickupCredentials", t =>
        {
            t.HasCheckConstraint("CK_PickupCredentials_Purpose", "\"Purpose\" IN ('pickup', 'delivery')");
            t.HasCheckConstraint("CK_PickupCredentials_Hashes", "octet_length(\"QrHash\") = 32 AND octet_length(\"OtpHash\") = 32");
            t.HasCheckConstraint("CK_PickupCredentials_FailedAttempts", "\"FailedAttempts\" BETWEEN 0 AND 5");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnType("uuid");
        b.Property(x => x.DeliveryId).HasColumnType("uuid").IsRequired();
        b.Property(x => x.DonationId).HasColumnType("uuid").IsRequired();
        b.Property(x => x.AssignmentId).HasColumnType("uuid").IsRequired();
        b.Property(x => x.IssuedToUserId).HasColumnType("uuid").IsRequired();
        b.Property(x => x.QrHash).HasColumnType("bytea").IsRequired();
        b.Property(x => x.OtpHash).HasColumnType("bytea").IsRequired();
        b.Property(x => x.Purpose).HasMaxLength(16).IsRequired();
        b.Property(x => x.IssuedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.ExpiresAtUtc).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.ReissueAvailableAtUtc).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.ConsumedAtUtc).HasColumnType("timestamp with time zone");
        b.HasIndex(x => new { x.DeliveryId, x.Purpose, x.ConsumedAtUtc });
        b.HasOne<ReliefDelivery>().WithMany().HasForeignKey(x => x.DeliveryId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DeliveryAssignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Donation>().WithMany().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.IssuedToUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
