using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> builder)
    {
        builder.ToTable("user_profiles", "public", table =>
        {
            table.HasCheckConstraint("user_profiles_name_not_empty", "length(trim(display_name)) > 0");
            table.HasCheckConstraint("user_profiles_name_length", "length(display_name) <= 100");
        });
        builder.HasKey(x => x.UserId).HasName("user_profiles_pkey");
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
        builder.Property(x => x.DisplayName).HasColumnName("display_name").HasColumnType("text").HasMaxLength(100).IsRequired();
        builder.Property(x => x.ProfileImageUrl).HasColumnName("profile_image_url").HasColumnType("text");
        builder.Property(x => x.MobileNumber).HasColumnName("mobile_number").HasColumnType("text").HasMaxLength(12);
        builder.Property(x => x.TermsAcceptedAtUtc).HasColumnName("terms_accepted_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.PrivacyAcceptedAtUtc).HasColumnName("privacy_accepted_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.HasOne(x => x.User).WithOne(x => x.Profile).HasForeignKey<UserProfile>(x => x.UserId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("user_profiles_user_fk");
    }
}
