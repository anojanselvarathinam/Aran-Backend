using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aran.IntegrationTests;

public sealed class RescueLinkWebApplicationFactory : WebApplicationFactory<Program>
{
    public static readonly string SigningKeyBase64 = Convert.ToBase64String(
        System.Text.Encoding.UTF8.GetBytes("integration-test-signing-key-32b-min!"));

    private readonly string _dbName = $"rescuelink-tests-{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:DefaultConnection",
            "Host=127.0.0.1;Database=aran_inmemory_placeholder;Username=inmemory;Password=inmemory");
        builder.UseSetting("Jwt:Issuer", "aran-test");
        builder.UseSetting("Jwt:Audience", "aran-api");
        builder.UseSetting("Jwt:SigningKey", SigningKeyBase64);

        builder.ConfigureTestServices(services =>
        {
            var descriptors = services.Where(d =>
                d.ServiceType == typeof(DbContextOptions<AranDbContext>) ||
                d.ServiceType == typeof(AranDbContext) ||
                d.ServiceType == typeof(IDbContextOptionsConfiguration<AranDbContext>)).ToList();
            foreach (var d in descriptors)
                services.Remove(d);

            // Additive claim-based handler: satisfies RoleScopeRequirement without AdminSession DB.
            services.AddSingleton<IAuthorizationHandler, TestRoleScopeAuthorizationHandler>();

            foreach (var d in services.Where(x => x.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)).ToList())
                services.Remove(d);

            services.AddDbContext<AranDbContext>(options => options.UseInMemoryDatabase(_dbName));
        });
    }

    public void EnsureAdminPrincipal(Guid userId, Guid sessionId)
    {
        EnsureUserRoles(userId, ["admin"]);
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var now = DateTime.UtcNow;
        if (!db.AdminSessions.Any(x => x.SessionId == sessionId))
        {
            db.AdminSessions.Add(new AdminSession
            {
                SessionId = sessionId,
                UserId = userId,
                CreatedAtUtc = now,
                LastActivityAtUtc = now,
                AbsoluteExpiresAtUtc = now.AddHours(8)
            });
        }

        db.SaveChanges();
    }

    public void EnsureMobilePrincipal(Guid userId, Guid sessionId, IEnumerable<string> roleCodes,
        DateTime? expiresAtUtc = null, DateTime? revokedAtUtc = null)
    {
        var roles = roleCodes.Distinct(StringComparer.Ordinal).ToArray();
        if (roles.Length == 0 || roles.Any(x => x == "admin"))
            throw new ArgumentException("Mobile test principals require one or more non-admin roles.", nameof(roleCodes));

        EnsureUserRoles(userId, roles);
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        if (!db.MobileSessions.Any(x => x.SessionId == sessionId))
        {
            var now = DateTime.UtcNow;
            db.MobileSessions.Add(new MobileSession
            {
                SessionId = sessionId,
                UserId = userId,
                CreatedAtUtc = now,
                ExpiresAtUtc = expiresAtUtc ?? now.AddDays(30),
                RevokedAtUtc = revokedAtUtc
            });
        }

        db.SaveChanges();
    }

    private void EnsureUserRoles(Guid userId, IEnumerable<string> roleCodes)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.Database.EnsureCreated();

        var scopes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["admin"] = "shared",
            ["normal_user"] = "shared",
            ["donor"] = "rescuelink",
            ["volunteer"] = "rescuelink",
            ["service_provider"] = "nearfix"
        };
        var codes = roleCodes.Distinct(StringComparer.Ordinal).ToArray();
        if (codes.Any(x => !scopes.ContainsKey(x)))
            throw new ArgumentException("Unsupported test role.", nameof(roleCodes));

        var email = $"{userId:N}@rescuelink.test";
        if (!db.Users.Any(x => x.UserId == userId))
        {
            db.Users.Add(new User
            {
                UserId = userId,
                LoginIdentifier = email,
                NormalizedLoginIdentifier = email,
                AccountStatus = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
        }

        foreach (var code in codes)
        {
            var role = db.Roles.SingleOrDefault(x => x.RoleCode == code && x.Scope == scopes[code]);
            if (role is null)
            {
                role = new Role { RoleId = Guid.NewGuid(), RoleCode = code, Scope = scopes[code] };
                db.Roles.Add(role);
            }

            if (!db.UserRoles.Any(x => x.UserId == userId && x.RoleId == role.RoleId))
                db.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.RoleId });
        }

        db.SaveChanges();
    }
}
