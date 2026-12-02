using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Aran.Api.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for EF migrations. Loads User Secrets and environment variables.
/// Never embeds credentials; fails clearly when the isolated connection is missing.
/// </summary>
public sealed class AranDbContextFactory : IDesignTimeDbContextFactory<AranDbContext>
{
    public AranDbContext CreateDbContext(string[] args)
    {
        var projectDir = Directory.GetCurrentDirectory();
        if (!File.Exists(Path.Combine(projectDir, "Aran.Api.csproj")))
        {
            var apiDir = Path.GetFullPath(Path.Combine(projectDir, "src", "Aran.Api"));
            if (File.Exists(Path.Combine(apiDir, "Aran.Api.csproj")))
                projectDir = apiDir;
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(projectDir)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddUserSecrets(typeof(AranDbContextFactory).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("Default")
            ?? configuration["SUPABASE_DB_CONNECTION"];

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Configure ConnectionStrings:Default (User Secrets or environment) for the isolated development database before running EF tools.");

        // Guard against accidental shared/prod targets during local Developer 01 work.
        var isLocalHost = connectionString.Contains("Host=127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("Host=localhost", StringComparison.OrdinalIgnoreCase);
        var isIsolatedTestDb = connectionString.Contains("Database=aran_rescuelink_test", StringComparison.OrdinalIgnoreCase);
        if (!isLocalHost || !isIsolatedTestDb)
        {
            throw new InvalidOperationException(
                "Design-time connection must target the isolated local test database (Host=localhost|127.0.0.1 and Database=aran_rescuelink_test).");
        }

        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new AranDbContext(options);
    }
}
