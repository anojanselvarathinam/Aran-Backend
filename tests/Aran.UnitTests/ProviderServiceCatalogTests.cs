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
using Aran.Api.Modules.NearFix.ServiceCategories;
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
public sealed class ProviderServiceCatalogTests : IDisposable
{
    private readonly string _connectionString = $"Data Source=services-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=5";
    private readonly SqliteConnection _anchor;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly IHost _host;
    private readonly Guid _admin = Guid.NewGuid(), _owner = Guid.NewGuid(), _other = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid(), _otherProvider = Guid.NewGuid();
    private readonly Guid _category = Guid.NewGuid(), _secondCategory = Guid.NewGuid(), _inactiveCategory = Guid.NewGuid();
    private readonly Guid _service = Guid.NewGuid(), _secondService = Guid.NewGuid(), _inactiveService = Guid.NewGuid();
    private readonly Guid _adminRole = Guid.NewGuid(), _providerRole = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public ProviderServiceCatalogTests()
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
            db.ServiceCategories.AddRange(
                new ServiceCategory { CategoryId = _category, Name = "Plumbing", IsActive = true },
                new ServiceCategory { CategoryId = _secondCategory, Name = "Electrical", IsActive = true },
                new ServiceCategory { CategoryId = _inactiveCategory, Name = "Inactive", IsActive = false });
            db.Services.AddRange(Entry(_service, _category, "A service"), Entry(_secondService, _secondCategory, "B service"),
                Entry(_inactiveService, _category, "Inactive service", false));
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
            services.AddControllers().AddApplicationPart(typeof(ServicesController).Assembly);
            services.AddOpenApi();
        }).Configure(app =>
        {
            app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
            app.UseEndpoints(e => { e.MapControllers(); e.MapOpenApi(); });
        })).Start();
    }

    [Fact]
    public async Task AdminCanCreateUpdateAndSoftDeleteWithoutLosingRegistrationHistory()
    {
        using var admin = Client(_admin, true);
        var created = await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = " Drain repair ", CategoryId = _category });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<ServiceResponse>())!;
        Assert.Equal("Drain repair", item.Name);
        Assert.NotNull(created.Headers.Location);
        using var provider = Client(_owner);
        Assert.Equal(HttpStatusCode.Created, (await Register(provider, item.ServiceId)).StatusCode);
        var updated = await admin.PutAsJsonAsync($"/api/services/{item.ServiceId}", new SaveServiceRequest
            { Name = "Repair", CategoryId = _secondCategory, Description = "Updated" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(item.CreatedAt, (await updated.Content.ReadFromJsonAsync<ServiceResponse>())!.CreatedAt);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{item.ServiceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{item.ServiceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await provider.GetAsync($"/api/services/{item.ServiceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Register(provider, item.ServiceId)).StatusCode);
        Assert.Empty((await provider.GetFromJsonAsync<ServiceResponse[]>($"/api/providers/{_provider}/services"))!);
        using var db = Db();
        Assert.False((await db.Services.SingleAsync(x => x.ServiceId == item.ServiceId)).IsActive);
        Assert.True((await db.ProviderServices.SingleAsync(x => x.ServiceId == item.ServiceId)).IsActive);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task ManagementRequiresAdminPolicyAndPersistedRole(string method)
    {
        var route = method == "POST" ? "/api/services" : $"/api/services/{_service}";
        foreach (var mode in new[] { 0, 1, 2 })
        {
            using var client = mode == 0 ? Client() : Client(_owner, mode == 2);
            using var message = new HttpRequestMessage(new HttpMethod(method), route)
                { Content = JsonContent.Create(new SaveServiceRequest { Name = "Denied", CategoryId = _category }) };
            Assert.Equal(mode == 0 ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, (await client.SendAsync(message)).StatusCode);
        }
        using var db = Db(); Assert.Equal(3, await db.Services.CountAsync());
        Assert.Equal("A service", (await db.Services.SingleAsync(x => x.ServiceId == _service)).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuspendedAccountsAndRevokedRolesCannotWrite(bool admin)
    {
        var user = admin ? _admin : _owner;
        using var client = Client(user, admin);
        using var db = Db();
        await db.Users.Where(x => x.UserId == user).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "suspended"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Write()).StatusCode);
        await db.Users.Where(x => x.UserId == user).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "active"));
        await db.UserRoles.Where(x => x.UserId == user).ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Write()).StatusCode);
        Task<HttpResponseMessage> Write() => admin ? client.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = "Denied", CategoryId = _category }) : Register(client, _service);
    }

    [Fact]
    public async Task ManyProvidersAndServicesAreAllowedAcrossCategoriesWithoutCategoryMembershipRestriction()
    {
        using var owner = Client(_owner); using var other = Client(_other);
        Assert.Equal(HttpStatusCode.Created, (await Register(owner, _service)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Register(owner, _secondService)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Register(other, _service)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Register(owner, _service)).StatusCode);
        using var db = Db(); Assert.Equal(3, await db.ProviderServices.CountAsync());
        Assert.Empty(await db.ProviderCategories.ToArrayAsync());
    }

    [Fact]
    public async Task RemovalIsOwnerScopedAndReactivationRetainsIdentityAndCreationTime()
    {
        using var owner = Client(_owner); using var other = Client(_other);
        var registered = await Register(owner, _service);
        var original = (await registered.Content.ReadFromJsonAsync<ProviderServiceRegistrationResponse>())!;
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/providers/me/services/{_service}")).StatusCode);
        // A supplied providerId is never trusted; ownership comes from the authenticated subject.
        var forged = await other.PostAsJsonAsync("/api/providers/me/services", new { serviceId = _service, providerId = _provider });
        Assert.Equal(_otherProvider, (await forged.Content.ReadFromJsonAsync<ProviderServiceRegistrationResponse>())!.ProviderId);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/providers/me/services/{_service}")).StatusCode);
        using (var db = Db())
        {
            Assert.Equal(2, await db.ProviderServices.CountAsync());
            Assert.False((await db.ProviderServices.SingleAsync(x => x.ProviderId == _provider)).IsActive);
            Assert.True((await db.ProviderServices.SingleAsync(x => x.ProviderId == _otherProvider)).IsActive);
        }
        var restored = (await (await Register(owner, _service)).Content.ReadFromJsonAsync<ProviderServiceRegistrationResponse>())!;
        Assert.Equal(original.CreatedAt, restored.CreatedAt);
        Assert.Equal(original.ProviderId, restored.ProviderId);
    }

    [Fact]
    public async Task PublicListingFiltersInactiveServicesCategoriesAndProvidersAndPaginates()
    {
        using var client = Client();
        var all = (await client.GetFromJsonAsync<ServiceResponse[]>("/api/services"))!;
        Assert.Equal(new[] { _service, _secondService }, all.Select(x => x.ServiceId));
        Assert.Single((await client.GetFromJsonAsync<ServiceResponse[]>($"/api/services?categoryId={_category}"))!);
        Assert.Equal(_secondService, Assert.Single((await client.GetFromJsonAsync<ServiceResponse[]>("/api/services?page=2&pageSize=1"))!).ServiceId);
        using var owner = Client(_owner); await Register(owner, _service);
        Assert.Single((await client.GetFromJsonAsync<ServiceResponse[]>($"/api/providers/{_provider}/services"))!);
        using var db = Db();
        await db.ServiceCategories.Where(x => x.CategoryId == _category).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        Assert.Empty((await client.GetFromJsonAsync<ServiceResponse[]>($"/api/providers/{_provider}/services"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/services/{_service}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Register(owner, _service)).StatusCode);
        await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s.SetProperty(x => x.VerificationStatus, ProviderVerificationStatus.Pending));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/providers/{_provider}/services")).StatusCode);
        await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s.SetProperty(x => x.VerificationStatus, ProviderVerificationStatus.Verified).SetProperty(x => x.IsActive, false));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/providers/{_provider}/services")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Register(owner, _secondService)).StatusCode);
    }

    [Fact]
    public async Task InvalidIdsFieldsAndInactiveTargetsAreRejected()
    {
        using var admin = Client(_admin, true); using var provider = Client(_owner);
        Assert.Equal(HttpStatusCode.Conflict, (await Register(provider, _inactiveService)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Register(provider, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(provider, Guid.Empty)).StatusCode);
        foreach (var name in new[] { "", "   ", new string('x', 151) })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = name, CategoryId = _category })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = "Test", CategoryId = _category, Description = new string('x', 2001) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = "Test", CategoryId = Guid.Empty })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = "Test", CategoryId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/services", new SaveServiceRequest { Name = "Test", CategoryId = _inactiveCategory })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/services/{Guid.NewGuid()}", new SaveServiceRequest { Name = "Test", CategoryId = _category })).StatusCode);
        foreach (var query in new[] { "page=0", "pageSize=101", "page=1000001", $"categoryId={Guid.Empty}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/services?" + query)).StatusCode);
    }

    [Fact]
    public async Task ConcurrentRegistrationAttemptsLeaveExactlyOneDurablePair()
    {
        using var first = Client(_owner); using var second = Client(_owner);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> Attempt(HttpClient client) { await start.Task; return await Register(client, _service); }
        var a = Task.Run(() => Attempt(first)); var b = Task.Run(() => Attempt(second)); start.SetResult();
        var responses = await Task.WhenAll(a, b);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        using var db = Db(); Assert.Single(await db.ProviderServices.ToArrayAsync());
    }

    [Fact]
    public async Task RegistrationEndpointsRejectAnonymousAndUnpersistedProviderClaims()
    {
        using var anonymous = Client(); using var forgedProvider = Client(_admin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Register(anonymous, _service)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync($"/api/providers/me/services/{_service}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Register(forgedProvider, _service)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await forgedProvider.DeleteAsync($"/api/providers/me/services/{_service}")).StatusCode);
    }

    [Fact]
    public async Task OwnerCanRemoveARegistrationAfterServiceDeactivation()
    {
        using var owner = Client(_owner); using var admin = Client(_admin, true);
        await Register(owner, _service);
        await admin.DeleteAsync($"/api/services/{_service}");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/providers/me/services/{_service}")).StatusCode);
        using var db = Db();
        Assert.False((await db.ProviderServices.SingleAsync()).IsActive);
        Assert.Equal(3, await db.Services.CountAsync());
    }

    [Fact]
    public async Task DatabaseConstraintsPreventDuplicatePairsAndDestructiveParentDeletion()
    {
        using var owner = Client(_owner); await Register(owner, _service);
        using (var db = Db())
        {
            db.ProviderServices.Add(new() { ProviderId = _provider, ServiceId = _service, CreatedAt = Created, UpdatedAt = Created });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        using var check = Db();
        await Assert.ThrowsAsync<SqliteException>(() => check.Services.Where(x => x.ServiceId == _service).ExecuteDeleteAsync());
        await Assert.ThrowsAsync<SqliteException>(() => check.Providers.Where(x => x.ProviderId == _provider).ExecuteDeleteAsync());
        await Assert.ThrowsAsync<SqliteException>(() => check.ServiceCategories.Where(x => x.CategoryId == _category).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task OpenApiDocumentContainsAllEightEndpointsWithoutStartingProductionApp()
    {
        using var client = Client();
        var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        foreach (var (path, methods) in new[] { ("/api/services", new[] { "get", "post" }),
            ("/api/services/{id}", new[] { "get", "put", "delete" }),
            ("/api/providers/{id}/services", new[] { "get" }), ("/api/providers/me/services", new[] { "post" }),
            ("/api/providers/me/services/{serviceId}", new[] { "delete" }) })
            foreach (var method in methods) Assert.True(paths.GetProperty(path).TryGetProperty(method, out _));
    }

    private static ServiceCatalogEntry Entry(Guid id, Guid category, string name, bool active = true) =>
        new() { ServiceId = id, CategoryId = category, Name = name, IsActive = active, CreatedAt = Created, UpdatedAt = Created };
    private static Task<HttpResponseMessage> Register(HttpClient client, Guid service) =>
        client.PostAsJsonAsync("/api/providers/me/services", new { serviceId = service });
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
