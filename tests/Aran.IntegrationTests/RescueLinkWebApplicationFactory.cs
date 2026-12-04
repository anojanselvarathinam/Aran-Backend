using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace Aran.IntegrationTests;

public sealed class RescueLinkWebApplicationFactory : WebApplicationFactory<Program>
{
    public static readonly string SigningKeyBase64 = Convert.ToBase64String(
        System.Text.Encoding.UTF8.GetBytes("integration-test-signing-key-32b-min!"));

    private readonly string _dbName = $"rescuelink-tests-{Guid.NewGuid():N}";

    internal TestInventoryRepository InventoryRepository => Services.GetRequiredService<TestInventoryRepository>();
    internal TestDonationRepository DonationRepository => Services.GetRequiredService<TestDonationRepository>();
    internal TestDeliveryRepository DeliveryRepository => Services.GetRequiredService<TestDeliveryRepository>();
    internal TestScreeningRepository ScreeningRepository => Services.GetRequiredService<TestScreeningRepository>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Testing avoids Program's Development-only connection probe, which otherwise opens Npgsql.
        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:DefaultConnection",
            "Host=127.0.0.1;Database=aran_inmemory_placeholder;Username=inmemory;Password=inmemory");
        builder.UseSetting("Jwt:Issuer", "aran-test");
        builder.UseSetting("Jwt:Audience", "aran-api");
        builder.UseSetting("Jwt:SigningKey", SigningKeyBase64);

        builder.ConfigureTestServices(services =>
        {
            // Test-only opt-in: production MVC continues honoring [NonController].
            services.AddControllers().ConfigureApplicationPartManager(manager =>
                manager.FeatureProviders.Add(new RescueLinkControllerTestFeatureProvider()));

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

            services.AddDbContext<AranDbContext>(options => options
                .UseInMemoryDatabase(_dbName));
            services.RemoveAll<IInventoryRepository>();
            services.AddSingleton<TestInventoryRepository>();
            services.AddSingleton<IInventoryRepository>(provider => provider.GetRequiredService<TestInventoryRepository>());
            services.RemoveAll<IDonationRepository>();
            services.AddSingleton<TestDonationRepository>();
            services.AddSingleton<IDonationRepository>(provider => provider.GetRequiredService<TestDonationRepository>());
            services.RemoveAll<IDeliveryRepository>();
            services.AddSingleton<TestDeliveryRepository>();
            services.AddSingleton<IDeliveryRepository>(provider => provider.GetRequiredService<TestDeliveryRepository>());
            services.RemoveAll<IScreeningRepository>();
            services.AddSingleton<TestScreeningRepository>();
            services.AddSingleton<IScreeningRepository>(provider => provider.GetRequiredService<TestScreeningRepository>());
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

internal sealed class RescueLinkControllerTestFeatureProvider : ControllerFeatureProvider
{
    protected override bool IsController(TypeInfo typeInfo) =>
        typeInfo.AsType() is var type && (type == typeof(DonationsController)
            || type == typeof(InventoryController) || type == typeof(DeliveriesController)
            || type == typeof(ScreeningController));
}
