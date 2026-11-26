
using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure;
using Aran.Api.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;

namespace Aran.Api.Configuration;

public static class DependencyInjection
{
    public static IServiceCollection AddApiServices(this IServiceCollection services)
    {
        services.AddOptions<SmtpOptions>().BindConfiguration(SmtpOptions.SectionName);
        services.AddOptions<OtpOptions>().BindConfiguration(OtpOptions.SectionName);
        services.AddScoped<IEmailSender, GmailEmailSender>();
        services.AddSingleton<IEmailOtpService, EmailOtpService>();
        services.AddScoped<IEmailOtpRequestService, EmailOtpRequestService>();
        services.AddScoped<IEmailOtpVerificationService, EmailOtpVerificationService>();
        services.AddSingleton<PasswordHashingService>();
        services.AddScoped<ILoginService, LoginService>();
        services.AddScoped<IRegistrationService, RegistrationService>();
        services.AddSingleton<JwtTokenService>();

        return services;
    }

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
