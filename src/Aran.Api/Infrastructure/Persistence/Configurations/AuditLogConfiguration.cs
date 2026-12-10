using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("audit_logs", "public", table =>
        {
            table.HasCheckConstraint("ck_audit_logs_module", "module IN ('Shared', 'NearFix', 'RescueLink')");
            table.HasCheckConstraint("ck_audit_logs_action", "action IN ('Created', 'Updated', 'Deleted', 'StatusChanged', 'RoleAssigned', 'RoleRemoved')");
            table.HasCheckConstraint("ck_audit_logs_entity_type", "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge', 'SosRequest', 'EmergencyContact', 'BookingCancellationRequest')");
        });
        builder.HasKey(x => x.AuditId).HasName("pk_audit_logs");
        builder.Property(x => x.AuditId).HasColumnName("audit_id").HasColumnType("uuid").ValueGeneratedNever();
        // Deliberately no FK: user/entity deletion must not delete history or erase its identifiers.
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid");
        builder.Property(x => x.Module).HasColumnName("module").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.EntityType).HasColumnName("entity_type").HasConversion<string>().HasMaxLength(64).IsRequired();
        builder.Property(x => x.EntityId).HasColumnName("entity_id").HasColumnType("uuid");
        builder.Property(x => x.OldValues).HasColumnName("old_values").HasColumnType("jsonb");
        builder.Property(x => x.NewValues).HasColumnName("new_values").HasColumnType("jsonb");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP")
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc)).IsRequired();
        builder.HasIndex(x => new { x.CreatedAt, x.AuditId }).IsDescending().HasDatabaseName("ix_audit_logs_history");
        builder.HasIndex(x => new { x.ActorUserId, x.CreatedAt, x.AuditId }).HasDatabaseName("ix_audit_logs_actor_history");
        builder.HasIndex(x => new { x.Module, x.CreatedAt, x.AuditId }).HasDatabaseName("ix_audit_logs_module_history");
        builder.HasIndex(x => new { x.EntityType, x.EntityId, x.CreatedAt, x.AuditId }).HasDatabaseName("ix_audit_logs_entity_history");
        foreach (var property in builder.Metadata.GetProperties())
            property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
    }
}
