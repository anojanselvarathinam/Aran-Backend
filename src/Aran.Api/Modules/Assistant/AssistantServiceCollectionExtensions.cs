using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Modules.Assistant;

public static class AssistantServiceCollectionExtensions
{
    public const string RateLimitPolicy = "assistant";

    /// <summary>Registers the Gemini chatbot proxy (GEMINI_API_KEY / GEMINI_MODEL).</summary>
    public static IServiceCollection AddAssistantServices(this IServiceCollection services)
    {
        // Logging is removed so the x-goog-api-key header is never written to logs.
        services.AddHttpClient<GeminiAssistantService>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            })
            .RemoveAllLoggers();

        services.Configure<RateLimiterOptions>(options =>
            options.AddPolicy(RateLimitPolicy, httpContext =>
            {
                var remoteIp = httpContext.Connection.RemoteIpAddress;
                var key = remoteIp is null
                    ? "unknown"
                    : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();
                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    SegmentsPerWindow = 6,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            }));

        return services;
    }
}
