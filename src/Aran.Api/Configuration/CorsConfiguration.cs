namespace Aran.Api.Configuration;

public static class CorsConfiguration
{
    public const string PolicyName = "ApprovedBrowserClients";

    public static IServiceCollection AddConfiguredCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        foreach (var origin in origins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                uri.AbsoluteUri.TrimEnd('/') != origin || uri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                origin.Contains('*'))
                throw new InvalidOperationException("Cors:AllowedOrigins must contain exact HTTP(S) origins.");
        }

        // Opt-in (Cors:AllowLocalhostAnyPort=true): accept http(s)://localhost or
        // 127.0.0.1 on any port, so team members can run the web app locally on
        // whatever port Flutter picks. Remote origins still need the exact list.
        var allowLocalhostAnyPort = configuration.GetValue<bool>("Cors:AllowLocalhostAnyPort");
        var exact = new HashSet<string>(origins, StringComparer.OrdinalIgnoreCase);

        services.AddCors(options => options.AddPolicy(PolicyName, policy => policy
            .SetIsOriginAllowed(origin => exact.Contains(origin) ||
                (allowLocalhostAnyPort && IsLocalhostOrigin(origin)))
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
            .WithHeaders("Authorization", "Content-Type", "Cache-Control")));
        return services;
    }

    internal static bool IsLocalhostOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        (uri.Host == "localhost" || uri.Host == "127.0.0.1") &&
        uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) &&
        uri.AbsoluteUri.TrimEnd('/') == origin;
}
