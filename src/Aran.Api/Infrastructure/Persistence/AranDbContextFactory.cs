using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Aran.Api.Infrastructure.Persistence;

internal sealed class AranDbContextFactory : IDesignTimeDbContextFactory<AranDbContext>
{
    public AranDbContext CreateDbContext(string[] args)
    {
        // Build the design-time model without loading application configuration or credentials.
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer().Options;
        return new AranDbContext(options);
    }
}
