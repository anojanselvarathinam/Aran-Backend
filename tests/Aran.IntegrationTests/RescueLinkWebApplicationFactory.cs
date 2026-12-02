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
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", "Host=127.0.0.1;Database=aran_test_placeholder;Username=x;Password=x");
        Environment.SetEnvironmentVariable("Authentication__JwtSigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Authentication__Issuer", "aran-test");
        Environment.SetEnvironmentVariable("Authentication__Audience", "aran-api");

        builder.UseEnvironment("Development");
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
