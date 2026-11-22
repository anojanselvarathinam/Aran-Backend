using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", "public", table =>
        {
            table.HasCheckConstraint("ck_users_login_identifier_non_empty", "btrim(login_identifier) <> ''");
            table.HasCheckConstraint("ck_users_normalized_login_identifier_non_empty", "btrim(normalized_login_identifier) <> ''");
            table.HasCheckConstraint(
                "users_valid_account_status",
                "account_status IN ('pending', 'active', 'inactive', 'suspended')");
        });

        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.LoginIdentifier).HasColumnName("login_identifier").HasColumnType("text").IsRequired();
        builder.Property(x => x.NormalizedLoginIdentifier).HasColumnName("normalized_login_identifier").HasColumnType("text").IsRequired();
        builder.HasIndex(x => x.NormalizedLoginIdentifier).IsUnique().HasDatabaseName("ux_users_normalized_login_identifier");
        builder.Property(x => x.AccountStatus).HasColumnName("account_status").HasColumnType("text").HasDefaultValue("active").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.LastLoginAt).HasColumnName("last_login_at").HasColumnType("timestamp with time zone");
    }
}
