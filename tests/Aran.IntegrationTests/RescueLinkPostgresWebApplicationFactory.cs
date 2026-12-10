using System.Text;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Aran.IntegrationTests;

/// <summary>
/// Hosts the API against isolated local PostgreSQL via User Secrets.
/// Accepts Develop Jwt:* keys or legacy Developer 01 Authentication:* keys.
/// </summary>
public sealed class RescueLinkPostgresWebApplicationFactory : WebApplicationFactory<Program>
{
    private static readonly string[] SecretsIds =
    [
        "384ba4e1-8c79-4eae-b929-dc7f27576deb",
        "931e33fa-ff1a-403e-843c-4a66f7c287f1"
    ];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var secrets = LoadSecrets();
        string? Get(string key) => secrets.TryGetValue(key, out var v) ? v : null;

        var cs = Get("ConnectionStrings:DefaultConnection")
            ?? Get("ConnectionStrings:Default")
            ?? Get("SUPABASE_DB_CONNECTION");
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("User Secrets must include a PostgreSQL connection string.");

        var issuer = Get("Jwt:Issuer") ?? Get("Authentication:Issuer") ?? "aran-test";
        var audience = Get("Jwt:Audience") ?? Get("Authentication:Audience") ?? "aran-api";
        var jwt = Get("Jwt:SigningKey");
        if (string.IsNullOrWhiteSpace(jwt))
        {
            var legacy = Get("Authentication:JwtSigningKey");
            if (string.IsNullOrWhiteSpace(legacy))
                throw new InvalidOperationException("User Secrets must include Jwt:SigningKey or Authentication:JwtSigningKey.");
            jwt = Convert.ToBase64String(Encoding.UTF8.GetBytes(legacy));
        }

        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", cs);
        builder.UseSetting("Jwt:Issuer", issuer);
        builder.UseSetting("Jwt:Audience", audience);
        builder.UseSetting("Jwt:SigningKey", jwt);

        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Events.OnTokenValidated = context => Task.CompletedTask;
            });
            // Claim-based handler succeeds RoleScopeRequirement when auth tables are absent.
            services.AddSingleton<IAuthorizationHandler, TestRoleScopeAuthorizationHandler>();

            // Isolated DB has RescueLink tables only — disable NearFix hosted workers.
            foreach (var d in services.Where(x => x.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)).ToList())
                services.Remove(d);
        });
    }

    public void EnsureAdminPrincipal(Guid userId, Guid sessionId)
    {
        // No-op against isolated RescueLink-only databases; authorization uses TestRoleScopeAuthorizationHandler.
        _ = userId;
        _ = sessionId;
    }

    private static Dictionary<string, string?> LoadSecrets()
    {
        foreach (var id in SecretsIds)
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "UserSecrets", id, "secrets.json");
            if (!File.Exists(path)) continue;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
                map[prop.Name] = prop.Value.GetString();
            return map;
        }

        throw new InvalidOperationException(
            "User Secrets file not found for Develop or Developer 01 secret ids. Configure JWT and connection secrets first.");
    }
}
