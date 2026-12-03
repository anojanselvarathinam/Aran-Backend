using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

// In-process HTTP tests, synthetic in-memory SQLite only; no production startup or secrets.
public sealed class ProviderServiceCoverageTests : IDisposable
{
    private readonly string _connectionString = $"Data Source=coverage-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=5";
    private readonly SqliteConnection _anchor;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly IHost _host;
    private readonly Guid _admin = Guid.NewGuid(), _owner = Guid.NewGuid(), _other = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid(), _otherProvider = Guid.NewGuid();
    private readonly Guid _adminRole = Guid.NewGuid(), _providerRole = Guid.NewGuid();

    public ProviderServiceCoverageTests()
    {
        _anchor = Open();
        using (var db = Db())
        {
            db.Database.EnsureCreated();
            db.Roles.AddRange(new Role { RoleId = _adminRole, RoleCode = "admin", Scope = "shared" },
                new Role { RoleId = _providerRole, RoleCode = "service_provider", Scope = "nearfix" });
            foreach (var id in new[] { _admin, _owner, _other })
                db.Users.Add(new User { UserId = id, LoginIdentifier = id + "@example.test",
                    NormalizedLoginIdentifier = id + "@example.test", AccountStatus = "active" });
            db.UserRoles.AddRange(new UserRole { UserId = _admin, RoleId = _adminRole },
                new UserRole { UserId = _owner, RoleId = _providerRole }, new UserRole { UserId = _other, RoleId = _providerRole });
            db.Providers.AddRange(new Provider { ProviderId = _provider, UserId = _owner, DisplayName = "First", VerificationStatus = ProviderVerificationStatus.Verified },
                new Provider { ProviderId = _otherProvider, UserId = _other, DisplayName = "Second", VerificationStatus = ProviderVerificationStatus.Verified });
            db.SaveChanges();
        }
        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddScoped(_ => Open());
            services.AddDbContext<AranDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<SqliteConnection>())
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
            services.AddProviderServices();
            services.AddSingleton<Aran.Api.Services.IEmailSender, SyntheticEmailSender>();
            services.AddSingleton<IProviderJobState, SyntheticProviderJobState>();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key, ValidateIssuer = true, ValidIssuer = "service-tests",
                    ValidateAudience = true, ValidAudience = "service-tests", ValidateLifetime = true,
                    RequireSignedTokens = true, RequireExpirationTime = true, ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                };
            });
            services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
            services.AddAuthorization(options =>
            {
                options.AddPolicy("SharedAdmin", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared")));
                options.AddPolicy("NearFixServiceProvider", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));
            });
            services.AddControllers().AddApplicationPart(typeof(ProviderServiceCoverageController).Assembly);
            services.AddOpenApi();
        }).Configure(app =>
        {
            app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
            app.UseEndpoints(e => { e.MapControllers(); e.MapOpenApi(); });
        })).Start();
    }

    private const string Route = "/api/providers/me/service-coverage";

    [Fact]
    public async Task CoverageStartsExplicitlyNullAndCanBeCreatedAndUpdatedWithoutChangingProviderState()
    {
        using var client = Client(_owner);
        var initial = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        using var json = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("serviceRadiusKm").ValueKind);
        Assert.Equal(_provider, json.RootElement.GetProperty("providerId").GetGuid());
        await Coordinates();
        using var beforeDb = Db();
        var before = await beforeDb.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == _provider);
        foreach (var radius in new[] { 30, 50, 1, 100 })
        {
            var response = await client.PutAsJsonAsync(Route, new { serviceRadiusKm = radius });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new ServiceCoverageResponse(_provider, radius), await response.Content.ReadFromJsonAsync<ServiceCoverageResponse>());
            Assert.Equal(new ServiceCoverageResponse(_provider, radius), await client.GetFromJsonAsync<ServiceCoverageResponse>(Route));
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("latitude", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("longitude", text, StringComparison.OrdinalIgnoreCase);
        }
        using var afterDb = Db();
        var after = await afterDb.Providers.SingleAsync(x => x.ProviderId == _provider);
        Assert.Equal(before.UserId, after.UserId);
        Assert.Equal(before.Latitude, after.Latitude); Assert.Equal(before.Longitude, after.Longitude);
        Assert.Equal(before.CreatedAt, after.CreatedAt); Assert.Equal(before.IsAvailable, after.IsAvailable);
        Assert.Equal(before.VerificationStatus, after.VerificationStatus); Assert.Equal(before.DisplayName, after.DisplayName);
        Assert.True(after.UpdatedAt >= before.UpdatedAt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"serviceRadiusKm\":null}")]
    [InlineData("{\"serviceRadiusKm\":0}")]
    [InlineData("{\"serviceRadiusKm\":101}")]
    [InlineData("{\"serviceRadiusKm\":-1}")]
    [InlineData("{\"serviceRadiusKm\":30.5}")]
    [InlineData("{\"serviceRadiusKm\":\"30\"}")]
    [InlineData("{\"serviceRadiusKm\":true}")]
    [InlineData("{\"serviceRadiusKm\":2147483648}")]
    public async Task InvalidRadiusBodiesAreRejectedWithoutMutation(string body)
    {
        await Coordinates();
        using var client = Client(_owner);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(Route, content)).StatusCode);
        using var db = Db(); Assert.Null((await db.Providers.SingleAsync(x => x.ProviderId == _provider)).ServiceRadiusKm);
    }

    [Fact]
    public async Task RegisteredCoordinatesAreRequiredAndRequestCoordinatesCannotReplaceThem()
    {
        using var client = Client(_owner);
        var response = await client.PutAsJsonAsync(Route, new { serviceRadiusKm = 30, latitude = 0, longitude = 0 });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var db = Db(); Assert.Null((await db.Providers.SingleAsync(x => x.ProviderId == _provider)).ServiceRadiusKm);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task BothEndpointsRequireTrustedPolicyPersistedEligibilityAndOwnedActiveProvider(string method)
    {
        await Coordinates();
        async Task<HttpStatusCode> Send(HttpClient client)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Route)
                { Content = method == "PUT" ? JsonContent.Create(new { serviceRadiusKm = 30 }) : null };
            return (await client.SendAsync(request)).StatusCode;
        }
        using var anonymous = Client(); Assert.Equal(HttpStatusCode.Unauthorized, await Send(anonymous));
        using var invalidToken = Client();
        invalidToken.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(invalidToken));
        using var admin = Client(_admin, true); Assert.Equal(HttpStatusCode.Forbidden, await Send(admin));
        using var forged = Client(_admin); Assert.Equal(HttpStatusCode.Forbidden, await Send(forged));
        using var unknown = Client(Guid.NewGuid()); Assert.Equal(HttpStatusCode.Forbidden, await Send(unknown));
        using var owner = Client(_owner);
        using var db = Db();
        await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "suspended"));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(owner));
        await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "active"));
        await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(owner));
        await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true));
        await db.UserRoles.Where(x => x.UserId == _owner).ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await Send(owner));
        db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _providerRole });
        await db.SaveChangesAsync();
        await db.Providers.Where(x => x.ProviderId == _provider).ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await Send(owner));
    }

    [Fact]
    public async Task SuppliedProviderIdentityCannotReadOrOverwriteAnotherProvidersCoverage()
    {
        await Coordinates();
        using var owner = Client(_owner); using var other = Client(_other);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(Route, new { serviceRadiusKm = 30 })).StatusCode);
        var response = await other.PutAsJsonAsync(Route, new { serviceRadiusKm = 70, providerId = _provider });
        Assert.Equal(new ServiceCoverageResponse(_otherProvider, 70), await response.Content.ReadFromJsonAsync<ServiceCoverageResponse>());
        Assert.Equal(new ServiceCoverageResponse(_otherProvider, 70), await other.GetFromJsonAsync<ServiceCoverageResponse>($"{Route}?providerId={_provider}"));
        Assert.Equal(new ServiceCoverageResponse(_provider, 30), await owner.GetFromJsonAsync<ServiceCoverageResponse>(Route));
    }

    [Fact]
    public async Task SwaggerContainsExactlyGetAndPutForCoverage()
    {
        using var client = Client();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var path = document.RootElement.GetProperty("paths").GetProperty(Route);
        Assert.Equal(new[] { "get", "put" }, path.EnumerateObject().Select(x => x.Name).OrderBy(x => x));
    }

    private async Task Coordinates()
    {
        using var db = Db();
        await db.Providers.ExecuteUpdateAsync(s => s.SetProperty(x => x.Latitude, 0d).SetProperty(x => x.Longitude, 0d));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString); connection.Open();
        SqliteTestCompatibility.Register(connection); return connection;
    }
    private AranDbContext Db() => new(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_anchor)
        .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
    private HttpClient Client(Guid? user = null, bool admin = false)
    {
        var client = _host.GetTestClient();
        if (!user.HasValue) return client;
        var role = admin ? "admin" : "service_provider"; var scope = admin ? "shared" : "nearfix";
        var claims = new Dictionary<string, object> { ["sub"] = user.ToString()!, ["role"] = new[] { role },
            ["role_scopes"] = new[] { new Dictionary<string, string> { ["roleCode"] = role, ["scope"] = scope } } };
        if (admin)
        {
            var sid = Guid.NewGuid(); var now = DateTime.UtcNow; claims["sid"] = sid.ToString("D");
            using var db = Db();
            db.AdminSessions.Add(new AdminSession { SessionId = sid, UserId = user.Value, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) }); db.SaveChanges();
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "service-tests", Audience = "service-tests", Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
    public void Dispose() { _host.Dispose(); _anchor.Dispose(); }
}
