using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("roles", "public", table =>
            table.HasCheckConstraint(
                "roles_valid_role_scope",
                "(role_code = 'admin' AND scope = 'shared') " +
                "OR (role_code = 'normal_user' AND scope = 'shared') " +
                "OR (role_code = 'service_provider' AND scope = 'nearfix') " +
                "OR (role_code = 'donor' AND scope = 'rescuelink') " +
                "OR (role_code = 'volunteer' AND scope = 'rescuelink')"));
        builder.HasKey(x => x.RoleId);
        builder.Property(x => x.RoleId).HasColumnName("role_id").HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.RoleCode).HasColumnName("role_code").HasColumnType("text").IsRequired();
        builder.HasIndex(x => x.RoleCode).IsUnique().HasDatabaseName("ux_roles_role_code");
        builder.Property(x => x.Scope).HasColumnName("scope").HasColumnType("text").IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasColumnType("text");
    }
}
