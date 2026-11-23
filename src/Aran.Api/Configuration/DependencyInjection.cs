namespace Aran.Api.Configuration;

using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;

public static class DependencyInjection
{
    public static IServiceCollection AddProviderServices(this IServiceCollection services)
    {
        services.AddScoped<IProviderService, ProviderService>();
        return services;
    }

    public static IServiceCollection AddServiceDiscoveryServices(this IServiceCollection services)
    {
        services.AddScoped<IServiceDiscoveryService, ServiceDiscoveryService>();
        return services;
    }
}
