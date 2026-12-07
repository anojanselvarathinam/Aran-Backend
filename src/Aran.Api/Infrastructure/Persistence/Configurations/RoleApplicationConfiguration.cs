using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RoleApplicationConfiguration : IEntityTypeConfiguration<RoleApplication>
{
    public void Configure(EntityTypeBuilder<RoleApplication> builder)
    {
        builder.ToTable("role_applications", "public", table =>
        {
            table.HasCheckConstraint("ck_role_applications_status", "status IN ('Pending', 'Approved', 'Rejected', 'Withdrawn')");
            table.HasCheckConstraint("ck_role_applications_reason", "length(trim(reason)) > 0 AND length(reason) <= 1000");
            table.HasCheckConstraint("ck_role_applications_notes", "review_notes IS NULL OR (length(trim(review_notes)) > 0 AND length(review_notes) <= 1000)");
            table.HasCheckConstraint("ck_role_applications_review", "(status IN ('Pending', 'Withdrawn') AND reviewed_by IS NULL AND reviewed_at IS NULL AND review_notes IS NULL) OR (status IN ('Approved', 'Rejected') AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND (status <> 'Rejected' OR review_notes IS NOT NULL))");
            table.HasCheckConstraint("ck_role_applications_reviewer", "reviewed_by IS NULL OR reviewed_by <> user_id");
            table.HasCheckConstraint("ck_role_applications_timestamps", "updated_at >= created_at AND (reviewed_at IS NULL OR (reviewed_at >= created_at AND reviewed_at <= updated_at))");
        });
        builder.HasKey(x => x.ApplicationId).HasName("pk_role_applications");
        builder.Property(x => x.ApplicationId).HasColumnName("application_id").HasColumnType("uuid").ValueGeneratedNever();
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
        builder.Property(x => x.RoleId).HasColumnName("role_id").HasColumnType("uuid");
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.Specialization).HasColumnName("provider_specialization").HasMaxLength(150);
        builder.Property(x => x.ExperienceYears).HasColumnName("provider_experience_years");
        builder.Property(x => x.ServiceArea).HasColumnName("provider_service_area").HasMaxLength(250);
        builder.Property(x => x.ProfessionalDescription).HasColumnName("provider_description").HasMaxLength(2000);
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(RoleApplicationStatus.Pending).IsRequired();
        builder.Property(x => x.ReviewedBy).HasColumnName("reviewed_by").HasColumnType("uuid");
        builder.Property(x => x.ReviewNotes).HasColumnName("review_notes").HasMaxLength(1000);
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at").HasColumnType("timestamp with time zone")
            .HasConversion(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP").HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP").HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_role_applications_users_user_id");
        builder.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_role_applications_roles_role_id");
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedBy).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_role_applications_users_reviewed_by");
        builder.HasIndex(x => new { x.UserId, x.RoleId }).IsUnique().HasFilter("status = 'Pending'")
            .HasDatabaseName("ux_role_applications_pending");
        builder.HasIndex(x => new { x.UserId, x.CreatedAt, x.ApplicationId }).IsDescending(false, true, true)
            .HasDatabaseName("ix_role_applications_user_history");
        builder.HasIndex(x => new { x.Status, x.CreatedAt, x.ApplicationId }).IsDescending(false, true, true)
            .HasDatabaseName("ix_role_applications_status_history");
        builder.HasIndex(x => x.RoleId).HasDatabaseName("ix_role_applications_role_id");
        builder.HasIndex(x => x.ReviewedBy).HasDatabaseName("ix_role_applications_reviewed_by");
    }
}
