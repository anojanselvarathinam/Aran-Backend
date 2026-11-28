using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Aran.Api.Infrastructure.Persistence;

/// <summary>
/// Supports offline migration scaffolding and SQL scripting without starting the API,
/// loading credentials, or running its development database connection probe.
/// </summary>
public sealed class AranDbContextFactory : IDesignTimeDbContextFactory<AranDbContext>
{
    public AranDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AranDbContext>().UseNpgsql().Options);
}
