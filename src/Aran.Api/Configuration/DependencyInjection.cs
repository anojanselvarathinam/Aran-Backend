using Aran.Api.Modules.RescueLink.Sos;

using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure;
using Aran.Api.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Aran.Api.Modules.RescueLink.DisasterInformation;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Shelters;

namespace Aran.Api.Configuration;

public static class DependencyInjection
{
    public static IServiceCollection AddApiServices(this IServiceCollection services)
    {
        services.AddOptions<SmtpOptions>()
            .BindConfiguration(SmtpOptions.SectionName);

        services.AddOptions<OtpOptions>()
            .BindConfiguration(OtpOptions.SectionName);

        services.AddOptions<AppsScriptOptions>()
            .BindConfiguration(AppsScriptOptions.SectionName);

        services.AddScoped<GmailEmailSender>();

        services.AddHttpClient<AppsScriptEmailSender>(
                client => client.Timeout = TimeSpan.FromSeconds(25))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            })
            .RemoveAllLoggers();

        services.AddScoped<IEmailSender>(provider =>
        {
            var transport = provider
                .GetRequiredService<IConfiguration>()["Email:Transport"]
                ?? "Smtp";

            return transport.Trim().ToLowerInvariant() switch
            {
                "smtp" => provider.GetRequiredService<GmailEmailSender>(),

                "appsscript" => provider
                    .GetRequiredService<AppsScriptEmailSender>(),

                _ => throw new InvalidOperationException(
                    "Unsupported Email:Transport configuration.")
            };
        });

        services.AddSingleton<IEmailOtpService, EmailOtpService>();

        services.AddScoped<IEmailOtpRequestService, EmailOtpRequestService>();

        services.AddScoped<IEmailOtpVerificationService, EmailOtpVerificationService>();

        services.AddScoped<IAdminSessionService, AdminSessionService>();

        services.AddScoped<PasswordRecoveryService>();

        services.AddScoped<MobileSessionService>();

        // Google and Facebook external login configuration
        services.AddOptions<Aran.Api.Services.ExternalLogin.ExternalLoginOptions>()
            .BindConfiguration(
                Aran.Api.Services.ExternalLogin.ExternalLoginOptions.SectionName);

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        // Google token verification
        // Disable HTTP client logging to protect sensitive tokens.
        services.AddHttpClient<
                Aran.Api.Services.ExternalLogin.GoogleIdTokenVerifier>()
            .RemoveAllLoggers();

        services.AddScoped<
            Aran.Api.Services.ExternalLogin.IExternalIdentityVerifier>(sp =>
                sp.GetRequiredService<
                    Aran.Api.Services.ExternalLogin.GoogleIdTokenVerifier>());

        // Facebook token verification
        // Disable HTTP client logging to protect tokens and app secrets.
        services.AddHttpClient<
                Aran.Api.Services.ExternalLogin.FacebookAccessTokenVerifier>()
            .RemoveAllLoggers();

        services.AddScoped<
            Aran.Api.Services.ExternalLogin.IExternalIdentityVerifier>(sp =>
                sp.GetRequiredService<
                    Aran.Api.Services.ExternalLogin.FacebookAccessTokenVerifier>());

        services.AddScoped<
            Aran.Api.Services.ExternalLogin.ExternalLoginService>();

        services.AddScoped<GuestService>();

        services.AddAuditLogServices();
        services.AddNotificationServices();
        services.AddProfileServices();
        services.AddRoleApplicationServices();
        services.AddRoleManagementServices();

        services.AddSingleton<PasswordHashingService>();

        services.AddScoped<ILoginService, LoginService>();

        services.AddScoped<IRegistrationService, RegistrationService>();

        services.AddSingleton<JwtTokenService>();

        return services;
    }

    public static IServiceCollection AddAuditLogServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddScoped<AuditLogService>();

        services.AddScoped<IAuditLogWriter>(provider =>
            provider.GetRequiredService<AuditLogService>());

        services.AddScoped<IAuditLogReader>(provider =>
            provider.GetRequiredService<AuditLogService>());

        return services;
    }

    public static IServiceCollection AddNotificationServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddHttpContextAccessor();

        services.AddScoped<NotificationService>();

        services.AddScoped<INotificationWriter>(provider =>
            provider.GetRequiredService<NotificationService>());

        services.AddScoped<INotificationInbox>(provider =>
            provider.GetRequiredService<NotificationService>());

        return services;
    }

    public static IServiceCollection AddProfileServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddHttpContextAccessor();

        services.AddScoped<IProfileService, ProfileService>();

        return services;
    }

    public static IServiceCollection AddProviderServices(
        this IServiceCollection services)
    {
        services.AddScoped<ProviderProvisioningService>();

        services.AddOptions<RoutingOptions>()
            .BindConfiguration(RoutingOptions.SectionName);

        services.AddHttpClient<IRoutingService, OpenRouteServiceClient>();

        services.AddOptions<ReverseGeocodingOptions>()
            .BindConfiguration(ReverseGeocodingOptions.SectionName);

        services.AddHttpClient<IReverseGeocodingService, NominatimReverseGeocodingService>();

        services.AddScoped<IProviderService, ProviderService>();

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddHttpContextAccessor();

        services.TryAddScoped<AuditLogService>();

        services.TryAddScoped<IAuditLogWriter>(provider =>
            provider.GetRequiredService<AuditLogService>());

        services.TryAddScoped<NotificationService>();

        services.AddScoped<NearFixServiceAccess>();

        services.AddScoped<IServiceCatalog, ServiceCatalog>();

        services.AddScoped<ServiceLabourChargeService>();

        services.AddScoped<
            IProviderServiceRegistrations,
            ProviderServiceRegistrations>();

        services.AddScoped<
            IProviderServiceCoverage,
            ProviderServiceCoverage>();

        services.AddScoped<IProviderJobState, BookingJobState>();

        services.AddScoped<BookingService>();

        services.AddScoped<ProviderNavigationService>();

        services.AddScoped<JobLifecycle>();

        services.AddScoped<IJobService, JobService>();

        services.AddScoped<JobEvidenceService>();

        services.AddScoped<TransportSettingService>();

        services.AddScoped<PaymentService>();

        services.AddScoped<
            Aran.Api.Modules.NearFix.Quotations.QuotationService>();

        services.AddScoped<AdminNearFixReadService>();

        services.AddScoped<JobRatingService>();

        services.AddScoped<NearFixComplaintService>();

        services.AddOptions<StartWorkOptions>()
            .BindConfiguration("NearFix:StartWork");

        services.AddOptions<NearFixLifecycleOptions>()
            .BindConfiguration("NearFix:Lifecycle");

        services.AddScoped<NearFixLifecycleProcessor>();

        services.AddHostedService<NearFixLifecycleWorker>();

        services.AddScoped<ProviderAvailabilityStore>();

        services.AddScoped<
            IProviderAvailabilityService,
            ProviderAvailabilityService>();

        services.AddScoped<ProviderScheduleService>();

        services.TryAddScoped<
            IProviderReminderSender,
            ProviderReminderSender>();

        services.AddScoped<ProviderInactivityProcessor>();

        services.AddOptions<ProviderInactivityOptions>()
            .BindConfiguration("NearFix:Inactivity");

        services.AddHostedService<ProviderInactivityWorker>();

        return services;
    }

    public static IServiceCollection AddRoleApplicationServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddHttpContextAccessor();

        services.TryAddScoped<AuditLogService>();

        services.TryAddScoped<IAuditLogWriter>(provider =>
            provider.GetRequiredService<AuditLogService>());

        services.AddScoped<RoleApplicationService>();

        services.AddHttpClient<SupabasePrivateNicStorage>();

        services.TryAddScoped<IPrivateNicStorage>(provider =>
        {
            var configuration =
                provider.GetRequiredService<IConfiguration>();

            return string.IsNullOrWhiteSpace(
                       configuration["ProviderIdentity:Storage:Url"]) ||
                   string.IsNullOrWhiteSpace(
                       configuration["ProviderIdentity:Storage:SecretKey"])

                ? new UnavailablePrivateNicStorage()

                : provider.GetRequiredService<SupabasePrivateNicStorage>();
        });

        services.AddScoped<ProviderIdentityService>();

        services.AddScoped<IRoleApplicationService>(provider =>
            provider.GetRequiredService<RoleApplicationService>());

        services.AddScoped<IRoleApplicationReviewService>(provider =>
            provider.GetRequiredService<RoleApplicationService>());

        return services;
    }

    public static IServiceCollection AddRoleManagementServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddHttpContextAccessor();

        services.AddScoped<RoleManagementService>();

        services.AddScoped<IRoleCatalog>(provider =>
            provider.GetRequiredService<RoleManagementService>());

        services.AddScoped<IRoleManagementService>(provider =>
            provider.GetRequiredService<RoleManagementService>());

        services.AddScoped<IDonorSelfActivation>(provider =>
            provider.GetRequiredService<RoleManagementService>());

        return services;
    }

    public static IServiceCollection AddServiceDiscoveryServices(
        this IServiceCollection services)
    {
        services.AddScoped<
            IServiceDiscoveryService,
            ServiceDiscoveryService>();

        return services;
    }

    /// <summary>
    /// RescueLink (Developer 01) module services.
    /// DbContext is registered by Program.cs.
    /// </summary>
    public static IServiceCollection AddRescueLinkServices(
        this IServiceCollection services)
    {
        services.AddOptions<EmergencyReceiverOptions>()
            .BindConfiguration(EmergencyReceiverOptions.SectionName)
            .Validate(options =>
                string.IsNullOrWhiteSpace(options.PhoneNumber)
                || SosPhone.IsValidMobile(options.PhoneNumber),
                "The configured RescueLink SOS demonstration receiver must be a valid mobile number.")
            .ValidateOnStart();

        services.AddOptions<TwilioSmsOptions>()
            .BindConfiguration(TwilioSmsOptions.SectionName);

        services.AddHttpClient<ISosSmsSender, TwilioSosSmsSender>(
            client => client.Timeout = TimeSpan.FromSeconds(15));

        // SOS SMS gateway fallback: only the configured numbers, never the same SOS twice per number.
        services.AddOptions<SosSmsFallbackOptions>()
            .BindConfiguration(SosSmsFallbackOptions.SectionName);
        services.AddSingleton<SosSmsFallbackService>();

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.TryAddScoped<GuestService>();

        services.AddScoped<IDonationRepository, DonationRepository>();

        services.AddScoped<IDonationService, DonationService>();

        services.AddScoped<IInventoryRepository, InventoryRepository>();

        services.AddScoped<IInventoryService, InventoryService>();

        services.AddScoped<IDeliveryRepository, DeliveryRepository>();

        services.AddScoped<IDeliveryService, DeliveryService>();

        services.AddScoped<
            Aran.Api.Modules.RescueLink.Volunteers.VolunteerTaskService>();

        services.AddScoped<IScreeningRepository, ScreeningRepository>();

        services.AddScoped<IScreeningService, ScreeningService>();

        services.AddScoped<IReliefWorkflowService, ReliefWorkflowService>();

        services.AddScoped<IReliefRequestService, ReliefRequestService>();

        services.AddScoped<
            IReliefLogisticsGateway,
            UnavailableReliefLogisticsGateway>();

        services.AddScoped<
            IDisasterInformationService,
            DisasterInformationService>();

        services.AddScoped<IShelterService, ShelterService>();

        return services;
    }
}