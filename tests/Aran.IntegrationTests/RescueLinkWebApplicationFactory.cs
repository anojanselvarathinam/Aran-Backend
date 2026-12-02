using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public sealed class RescueLinkWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "integration-test-signing-key-32b-min!";
    private readonly string _dbName = $"rescuelink-tests-{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // UseSetting wins over appsettings/user-secrets for host configuration.
        builder.UseSetting("ConnectionStrings:Default", "Host=127.0.0.1;Database=aran_inmemory_placeholder;Username=inmemory;Password=inmemory");
        builder.UseSetting("Authentication:JwtSigningKey", SigningKey);
        builder.UseSetting("Authentication:Issuer", "aran-test");
        builder.UseSetting("Authentication:Audience", "aran-api");

        builder.ConfigureServices(services =>
        {
            var descriptors = services.Where(d =>
                d.ServiceType == typeof(DbContextOptions<AranDbContext>) ||
                d.ServiceType == typeof(AranDbContext) ||
                d.ServiceType == typeof(IDbContextOptionsConfiguration<AranDbContext>)).ToList();
            foreach (var d in descriptors)
                services.Remove(d);

            services.AddDbContext<AranDbContext>(options => options.UseInMemoryDatabase(_dbName));
        });
    }
}
