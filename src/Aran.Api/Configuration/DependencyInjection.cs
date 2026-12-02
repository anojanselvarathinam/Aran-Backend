namespace Aran.Api.Configuration;

using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.DisasterInformation;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Shelters;
using Microsoft.EntityFrameworkCore;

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
        services.AddScoped<IReliefRequestService, ReliefRequestService>();
        services.AddScoped<IReliefLogisticsGateway, UnavailableReliefLogisticsGateway>();
        services.AddScoped<IDisasterInformationService, DisasterInformationService>();
        services.AddScoped<IShelterService, ShelterService>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        return services;
    }
}
