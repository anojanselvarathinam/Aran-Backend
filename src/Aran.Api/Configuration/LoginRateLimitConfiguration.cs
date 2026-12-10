using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Configuration;

public static class LoginRateLimitConfiguration
{
    public static void AddLoginPolicy(RateLimiterOptions options, int permitLimit, int windowSeconds)
    {
        if (permitLimit is < 1 or > 100 || windowSeconds is < 1 or > 3600)
            throw new InvalidOperationException("Authentication:LoginRateLimit settings are out of range.");

        options.AddPolicy("login", httpContext =>
        {
            // Trust the connection address only. A reverse proxy needs an explicitly
            // configured trusted-proxy pipeline before forwarded headers can be used.
            var remoteIp = httpContext.Connection.RemoteIpAddress;
            var key = remoteIp is null ? "unknown" :
                (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();
            return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                SegmentsPerWindow = Math.Min(6, windowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
    }
}
