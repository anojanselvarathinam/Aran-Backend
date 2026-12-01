using System.Data.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Aran.Api.Infrastructure.Persistence;

/// <summary>
/// Keeps EF model and migration operations offline unless a design-time database
/// connection is explicitly enabled. Connected operations use the API's normal
/// application configuration sources.
/// </summary>
public sealed class AranDbContextFactory : IDesignTimeDbContextFactory<AranDbContext>
{
    public const string DatabaseConnectionApprovalVariable = "ARAN_EF_ALLOW_DATABASE_CONNECTION";

    public AranDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AranDbContext>();

        if (!IsDatabaseConnectionApproved())
        {
            options.UseNpgsql();
            options.AddInterceptors(new DesignTimeConnectionGuard());
            return new AranDbContext(options.Options);
        }

        var contentRoot = ResolveApiProjectDirectory();
        var applicationName = typeof(AranDbContextFactory).Assembly.GetName().Name
            ?? throw new InvalidOperationException("Could not determine the API application name for EF design-time configuration.");

        // Match the API's appsettings, environment-specific appsettings, Development
        // User Secrets, environment variable, and command-line configuration sources.
        // The explicit content root keeps this working when dotnet ef runs at repo root.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = applicationName,
            ContentRootPath = contentRoot
        });

        var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "EF design-time database access was explicitly enabled, but 'ConnectionStrings:DefaultConnection' is missing from configuration.");
        }

        options.UseNpgsql(connectionString);
        return new AranDbContext(options.Options);
    }

    private static bool IsDatabaseConnectionApproved()
        => string.Equals(
            Environment.GetEnvironmentVariable(DatabaseConnectionApprovalVariable),
            "YES",
            StringComparison.Ordinal);

    private static string ResolveApiProjectDirectory()
    {
        var starts = new[]
            {
                Directory.GetCurrentDirectory(),
                AppContext.BaseDirectory,
                Path.GetDirectoryName(typeof(AranDbContextFactory).Assembly.Location)
            }
            .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            .Select(path => Path.GetFullPath(path!))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var start in starts)
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Aran.Api.csproj")))
                    return directory.FullName;

                var repositoryProject = Path.Combine(directory.FullName, "src", "Aran.Api");
                if (File.Exists(Path.Combine(repositoryProject, "Aran.Api.csproj")))
                    return repositoryProject;
            }
        }

        throw new InvalidOperationException(
            "Could not locate src/Aran.Api/Aran.Api.csproj to load EF design-time configuration.");
    }

    private sealed class DesignTimeConnectionGuard : DbConnectionInterceptor
    {
        private static InvalidOperationException CreateException()
            => new(
                "This EF design-time operation attempted to connect while database access was disabled. " +
                "Configure 'ConnectionStrings:DefaultConnection' and set " +
                $"{DatabaseConnectionApprovalVariable}=YES in the current process to authorize a connection.");

        public override InterceptionResult ConnectionOpening(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result)
            => throw CreateException();

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromException<InterceptionResult>(CreateException());
    }
}
