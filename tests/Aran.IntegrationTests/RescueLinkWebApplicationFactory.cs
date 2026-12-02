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

namespace Aran.IntegrationTests;

public sealed class RescueLinkWebApplicationFactory : WebApplicationFactory<Program>
{
    public static readonly string SigningKeyBase64 = Convert.ToBase64String(
        System.Text.Encoding.UTF8.GetBytes("integration-test-signing-key-32b-min!"));

    private readonly string _dbName = $"rescuelink-tests-{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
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
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.Database.EnsureCreated();

        if (!db.Roles.Any(x => x.RoleCode == "admin" && x.Scope == "shared"))
        {
            db.Roles.Add(new Role
            {
                RoleId = Guid.NewGuid(),
                RoleCode = "admin",
                Scope = "shared"
            });
            db.SaveChanges();
        }

        var role = db.Roles.Single(x => x.RoleCode == "admin" && x.Scope == "shared");
        if (!db.Users.Any(x => x.UserId == userId))
        {
            var email = $"{userId:N}@rescuelink.test";
            db.Users.Add(new User
            {
                UserId = userId,
                LoginIdentifier = email,
                NormalizedLoginIdentifier = email,
                AccountStatus = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.RoleId });
        }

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
}
