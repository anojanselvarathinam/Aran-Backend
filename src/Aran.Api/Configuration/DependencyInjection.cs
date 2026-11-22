namespace Aran.Api.Configuration;

using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;

public static class DependencyInjection
{
    public static IServiceCollection AddApiServices(this IServiceCollection services)
    {
        services.AddSingleton<PasswordHashingService>();
        services.AddScoped<ILoginService, LoginService>();
        services.AddScoped<IRegistrationService, RegistrationService>();
        services.AddSingleton<JwtTokenService>();
        return services;
    }
}
