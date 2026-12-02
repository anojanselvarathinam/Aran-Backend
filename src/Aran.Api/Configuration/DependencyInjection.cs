namespace Aran.Api.Configuration;

using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Aran.Api.Modules.RescueLink.Relief;

// TODO: Register completed shared and module services here when implementations are ready.
public static class DependencyInjection
{
    public static IServiceCollection AddAranPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default") ?? configuration["SUPABASE_DB_CONNECTION"];
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Configure ConnectionStrings:Default or SUPABASE_DB_CONNECTION.");
        services.AddDbContext<AranDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IReliefWorkflowService, ReliefWorkflowService>();
        return services;
    }
}
