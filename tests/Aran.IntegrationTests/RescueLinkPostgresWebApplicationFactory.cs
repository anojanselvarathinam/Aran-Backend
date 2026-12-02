using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Aran.IntegrationTests;

/// <summary>
/// Hosts the API against the isolated local PostgreSQL database via User Secrets JSON.
/// Uses UseSetting so values are not overridden by ambient configuration.
/// </summary>
public sealed class RescueLinkPostgresWebApplicationFactory : WebApplicationFactory<Program>
{
    private static readonly string SecretsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "UserSecrets", "931e33fa-ff1a-403e-843c-4a66f7c287f1", "secrets.json");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (!File.Exists(SecretsPath))
            throw new InvalidOperationException("User Secrets file not found. Configure ConnectionStrings:Default and JWT secrets first.");

        using var doc = JsonDocument.Parse(File.ReadAllText(SecretsPath));
        string? Get(string key) => doc.RootElement.TryGetProperty(key, out var v) ? v.GetString() : null;

        var cs = Get("ConnectionStrings:Default");
        var jwt = Get("Authentication:JwtSigningKey");
        var issuer = Get("Authentication:Issuer");
        var audience = Get("Authentication:Audience");
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(jwt))
            throw new InvalidOperationException("User Secrets must include ConnectionStrings:Default and Authentication:JwtSigningKey.");

        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Default", cs);
        builder.UseSetting("Authentication:JwtSigningKey", jwt);
        if (!string.IsNullOrWhiteSpace(issuer))
            builder.UseSetting("Authentication:Issuer", issuer);
        if (!string.IsNullOrWhiteSpace(audience))
            builder.UseSetting("Authentication:Audience", audience);
    }
}
