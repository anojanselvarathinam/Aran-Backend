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
            table.HasCheckConstraint("users_login_not_empty", "length(trim(login_identifier)) > 0");
            table.HasCheckConstraint("users_normalized_login_not_empty", "length(trim(normalized_login_identifier)) > 0");
            table.HasCheckConstraint("users_valid_username", "(username IS NULL AND normalized_username IS NULL) OR (username IS NOT NULL AND normalized_username IS NOT NULL AND length(username) BETWEEN 3 AND 32 AND username ~ '^[A-Za-z0-9._-]+$' AND normalized_username = lower(username))");
            table.HasCheckConstraint(
                "users_valid_account_status",
                "account_status = ANY (ARRAY['pending'::text, 'active'::text, 'inactive'::text, 'suspended'::text])");
        });

        builder.HasKey(x => x.UserId).HasName("users_pkey");
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.LoginIdentifier).HasColumnName("login_identifier").HasColumnType("text").IsRequired();
        builder.Property(x => x.NormalizedLoginIdentifier).HasColumnName("normalized_login_identifier").HasColumnType("text").IsRequired();
        builder.Property(x => x.Username).HasColumnName("username").HasColumnType("text");
        builder.Property(x => x.NormalizedUsername).HasColumnName("normalized_username").HasColumnType("text");
        builder.HasIndex(x => x.NormalizedUsername).IsUnique().HasFilter("normalized_username IS NOT NULL").HasDatabaseName("users_normalized_username_key");
        builder.HasIndex(x => x.NormalizedLoginIdentifier).IsUnique().HasDatabaseName("users_normalized_login_identifier_key");
        builder.Property(x => x.AccountStatus).HasColumnName("account_status").HasColumnType("text").HasDefaultValue("active").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()").IsRequired();
        builder.Property(x => x.LastLoginAt).HasColumnName("last_login_at").HasColumnType("timestamp with time zone");
    }
}
