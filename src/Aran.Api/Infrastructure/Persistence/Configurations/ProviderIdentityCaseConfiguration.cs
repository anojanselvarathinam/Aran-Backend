using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderIdentityCaseConfiguration : IEntityTypeConfiguration<ProviderIdentityCase>
{
    public void Configure(EntityTypeBuilder<ProviderIdentityCase> builder)
    {
        builder.ToTable("provider_identity_cases", "public", table =>
        {
            table.HasCheckConstraint("provider_identity_status", "status IN ('Draft','Submitted','CorrectionRequired','Approved','Rejected')");
            table.HasCheckConstraint("provider_identity_review_pair", "(reviewed_by IS NULL) = (reviewed_at_utc IS NULL)");
            table.HasCheckConstraint("provider_identity_submission", "status NOT IN ('Submitted','Approved','Rejected') OR (front_storage_key IS NOT NULL AND back_storage_key IS NOT NULL AND submitted_at_utc IS NOT NULL)");
        });
        builder.HasKey(x => x.ApplicationId);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
        builder.Property(x => x.FrontStorageKey).HasMaxLength(64);
        builder.Property(x => x.BackStorageKey).HasMaxLength(64);
        builder.Property(x => x.FrontSha256).HasMaxLength(64);
        builder.Property(x => x.BackSha256).HasMaxLength(64);
        builder.Property(x => x.FrontContentType).HasMaxLength(16);
        builder.Property(x => x.BackContentType).HasMaxLength(16);
        builder.Property(x => x.FaceStorageKey).HasMaxLength(64);
        builder.Property(x => x.FaceSha256).HasMaxLength(64);
        builder.Property(x => x.FaceContentType).HasMaxLength(16);
        builder.Property(x => x.ReviewReason).HasMaxLength(1000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => x.UserId).HasDatabaseName("ix_provider_identity_owner");
        builder.HasIndex(x => x.Status).HasDatabaseName("ix_provider_identity_status");
        builder.HasIndex(x => x.ReviewedBy).HasDatabaseName("ix_provider_identity_reviewer");
        builder.HasOne<RoleApplication>().WithOne().HasForeignKey<ProviderIdentityCase>(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedBy).OnDelete(DeleteBehavior.Restrict);
        foreach (var property in builder.Metadata.GetProperties())
            property.SetColumnName(System.Text.RegularExpressions.Regex.Replace(property.Name, "(?<!^)([A-Z])", "_$1").ToLowerInvariant());
    }
}
