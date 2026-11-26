
using Aran.Api.Infrastructure.Persistence.Configurations;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    // NearFix Entities
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<ProviderCategory> ProviderCategories => Set<ProviderCategory>();

    // Authentication Entities
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserCredential> UserCredentials => Set<UserCredential>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<EmailOtpChallenge> EmailOtpChallenges => Set<EmailOtpChallenge>();

    public AranDbContext(DbContextOptions<AranDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // NearFix category collation
        modelBuilder.HasCollation(
            "nearfix",
            ServiceCategoryConfiguration.NameCollation,
            locale: "und-u-ks-level2",
            provider: "icu",
            deterministic: false);

        // NearFix configurations
        modelBuilder.ApplyConfiguration(new ServiceCategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderCategoryConfiguration());

        // Authentication configurations
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserCredentialConfiguration());
        modelBuilder.ApplyConfiguration(new UserProfileConfiguration());
        modelBuilder.ApplyConfiguration(new EmailOtpChallengeConfiguration());
    }
}
