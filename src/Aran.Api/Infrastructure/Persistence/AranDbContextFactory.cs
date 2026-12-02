using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Aran.Api.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF migrations. Uses environment variables when present;
/// otherwise a local-only placeholder that is never applied to shared Supabase.
/// </summary>
public sealed class AranDbContextFactory : IDesignTimeDbContextFactory<AranDbContext>
{
    public AranDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? Environment.GetEnvironmentVariable("SUPABASE_DB_CONNECTION")
            ?? "Host=127.0.0.1;Port=5432;Database=aran_rescuelink_dev;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql(cs)
            .Options;
        return new AranDbContext(options);
    }
}
