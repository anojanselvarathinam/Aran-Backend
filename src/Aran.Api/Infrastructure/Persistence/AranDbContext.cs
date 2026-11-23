
using Aran.Api.Infrastructure.Persistence.Configurations;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();

    public DbSet<Provider> Providers => Set<Provider>();

    public DbSet<ProviderCategory> ProviderCategories => Set<ProviderCategory>();

    public AranDbContext(
        DbContextOptions<AranDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Ignore case while retaining accent differences for category names.
        modelBuilder.HasCollation(
            "nearfix",
            ServiceCategoryConfiguration.NameCollation,
            locale: "und-u-ks-level2",
            provider: "icu",
            deterministic: false);

        modelBuilder.ApplyConfiguration(new ServiceCategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderCategoryConfiguration());
    }
}
