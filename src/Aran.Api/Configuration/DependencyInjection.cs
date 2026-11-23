namespace Aran.Api.Configuration;

using Aran.Api.Modules.NearFix.Providers;

public static class DependencyInjection
{
    public static IServiceCollection AddProviderServices(this IServiceCollection services)
    {
        services.AddScoped<IProviderService, ProviderService>();
        return services;
    }
}
