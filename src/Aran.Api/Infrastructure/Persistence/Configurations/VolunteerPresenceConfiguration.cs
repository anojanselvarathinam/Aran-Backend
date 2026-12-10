using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Volunteers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class VolunteerPresenceConfiguration : IEntityTypeConfiguration<VolunteerPresence>
{
    public void Configure(EntityTypeBuilder<VolunteerPresence> b)
    {
        b.ToTable("VolunteerPresence", t =>
        {
            t.HasCheckConstraint("CK_VolunteerPresence_Latitude", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("CK_VolunteerPresence_Longitude", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("CK_VolunteerPresence_CoordinatesTogether", "(\"Latitude\" IS NULL) = (\"Longitude\" IS NULL)");
        });
        b.HasKey(x => x.UserId).HasName("PK_VolunteerPresence");
        b.Property(x => x.UserId).HasColumnType("uuid");
        b.Property(x => x.IsOnline).IsRequired();
        b.Property(x => x.OnlineSinceUtc).HasColumnType("timestamp with time zone");
        b.Property(x => x.LastSeenAtUtc).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<User>().WithOne().HasForeignKey<VolunteerPresence>(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_VolunteerPresence_Users_UserId");
        b.HasIndex(x => x.IsOnline).HasDatabaseName("IX_VolunteerPresence_IsOnline");
    }
}
