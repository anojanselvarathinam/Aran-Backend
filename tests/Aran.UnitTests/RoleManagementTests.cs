using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

namespace Aran.UnitTests;

public sealed class RoleManagementTests : IDisposable
{
    private readonly string _connectionString = $"Data Source=RoleManagement-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=10";
    private readonly SqliteConnection _anchor;
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly Guid _owner = Guid.NewGuid(), _other = Guid.NewGuid(), _admin = Guid.NewGuid();
    private readonly Dictionary<string, Guid> _roles = new();
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new();
    private readonly IHost _host;
    private readonly HttpClient _client;

    public RoleManagementTests()
    {
        _anchor = OpenConnection();
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_anchor)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
            foreach (var (code, scope) in new[] { ("admin", "shared"), ("normal_user", "shared"),
                ("service_provider", "nearfix"), ("volunteer", "rescuelink"), ("donor", "rescuelink") })
            {
                var id = Guid.NewGuid();
                _roles.Add(code, id);
                db.Roles.Add(new Role { RoleId = id, RoleCode = code, Scope = scope });
            }
            foreach (var id in new[] { _owner, _other, _admin })
                db.Users.Add(new User { UserId = id, LoginIdentifier = id + "@private.test", NormalizedLoginIdentifier = id + "@private.test",
                    AccountStatus = "active", Credential = new UserCredential { PasswordHash = "private-password-hash" } });
            db.UserRoles.Add(new UserRole { UserId = _admin, RoleId = _roles["admin"] });
            db.SaveChanges();
        }
        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            // Every request has a separate connection, including the concurrency tests.
            services.AddScoped(_ => OpenConnection());
            services.AddDbContext<AranDbContext>((provider, options) => options.UseSqlite(provider.GetRequiredService<SqliteConnection>())
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
            services.AddSingleton<TimeProvider>(_clock);
            services.AddRoleManagementServices();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                    ValidateIssuer = true, ValidIssuer = "role-management-tests",
                    ValidateAudience = true, ValidAudience = "role-management-tests",
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                };
            });
            services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
            services.AddAuthorization(options => options.AddPolicy("SharedAdmin", policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared"))));
            services.AddControllers().AddApplicationPart(typeof(RolesController).Assembly);
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).Start();
        _client = _host.GetTestClient();
    }

    private string UserRoute(Guid? user = null) => $"/api/admin/users/{user ?? _owner}/roles";
    private Task<HttpResponseMessage> Assign(string role = "donor", Guid? user = null)
        => _client.PostAsJsonAsync(UserRoute(user), new { roleId = _roles[role] });

    [Fact]
    public async Task CatalogIsAuthenticatedOrderedMinimalAndPrivate()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/roles")).StatusCode);
        Authorize(_owner);
        var response = await _client.GetAsync("/api/roles");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPrivate(response);
        var items = (await response.Content.ReadFromJsonAsync<RoleResponse[]>())!;
        Assert.Equal(new[] { "admin", "donor", "normal_user", "service_provider", "volunteer" }, items.Select(x => x.RoleCode));
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.All(json.RootElement.EnumerateArray(), item => Assert.Equal(new[] { "roleCode", "roleId", "scope" }, item.EnumerateObject().Select(x => x.Name).Order()));
    }

    [Theory]
    [InlineData("normal_user")]
    [InlineData("donor")]
    public async Task AssignmentPersistsOnlyRequestedRoleAndReturnsMinimalResponse(string role)
    {
        Authorize(_admin, "admin");
        var response = await Assign(role);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertPrivate(response);
        var assigned = (await response.Content.ReadFromJsonAsync<AssignedRoleResponse>())!;
        Assert.Equal(_roles[role], assigned.RoleId);
        Assert.Equal(_clock.Utc, assigned.AssignedAt);
        var listResponse = await _client.GetAsync(UserRoute());
        AssertPrivate(listResponse);
        Assert.Equal(assigned, Assert.Single((await listResponse.Content.ReadFromJsonAsync<AssignedRoleResponse[]>())!));
        using var db = new AranDbContext(_options);
        Assert.Single(await db.UserRoles.Where(x => x.UserId == _owner).ToListAsync());
        Assert.Equal("active", (await db.Users.FindAsync(_owner))!.AccountStatus);
        Assert.Empty(await db.RoleApplications.ToListAsync());
        Assert.Empty(await db.Providers.ToListAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
        Assert.Empty(await db.Notifications.ToListAsync());
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "assignedAt", "roleCode", "roleId", "scope" }, json.RootElement.EnumerateObject().Select(x => x.Name).Order());
    }

    [Theory]
    [InlineData("get")]
    [InlineData("post")]
    [InlineData("delete")]
    public async Task AdminEndpointsRequireAuthenticationPolicyAndPersistedMembership(string method)
    {
        Task<HttpResponseMessage> Send() => method switch
        {
            "get" => _client.GetAsync(UserRoute()),
            "post" => Assign(),
            _ => _client.DeleteAsync(UserRoute() + "/" + _roles["donor"])
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send()).StatusCode);
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send()).StatusCode);
        Authorize(_owner, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send()).StatusCode);
        Authorize(_admin, "admin");
        using var db = new AranDbContext(_options);
        await db.UserRoles.Where(x => x.UserId == _admin).ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send()).StatusCode);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("inactive")]
    [InlineData("suspended")]
    public async Task InactiveAdministratorCannotReadAssignOrRemove(string status)
    {
        using var db = new AranDbContext(_options);
        await db.Users.Where(x => x.UserId == _admin).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, status));
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(UserRoute())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assign()).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.DeleteAsync(UserRoute() + "/" + _roles["donor"])).StatusCode);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("inactive")]
    [InlineData("suspended")]
    public async Task InactiveTargetIsNotActivatedOrAssigned(string status)
    {
        using var db = new AranDbContext(_options);
        await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, status));
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Conflict, (await Assign()).StatusCode);
        Assert.Equal(status, (await db.Users.FindAsync(_owner))!.AccountStatus);
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Theory]
    [InlineData("service_provider")]
    [InlineData("volunteer")]
    public async Task HistoricalApprovalCannotBypassApplicationWorkflow(string role)
    {
        using var db = new AranDbContext(_options);
        db.RoleApplications.Add(new RoleApplication { ApplicationId = Guid.NewGuid(), UserId = _owner, RoleId = _roles[role],
            Reason = "Historical", Status = RoleApplicationStatus.Approved, ReviewedBy = _admin,
            ReviewedAt = _clock.Utc.UtcDateTime, CreatedAt = _clock.Utc.UtcDateTime, UpdatedAt = _clock.Utc.UtcDateTime });
        await db.SaveChangesAsync();
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Conflict, (await Assign(role)).StatusCode);
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
        Assert.Equal(RoleApplicationStatus.Approved, (await db.RoleApplications.SingleAsync()).Status);
    }

    [Fact]
    public async Task PendingApplicationAndDuplicateAssignmentReturnConflict()
    {
        Authorize(_admin, "admin");
        using var db = new AranDbContext(_options);
        db.RoleApplications.Add(new RoleApplication { ApplicationId = Guid.NewGuid(), UserId = _owner, RoleId = _roles["donor"],
            Reason = "Existing", Status = RoleApplicationStatus.Pending, CreatedAt = _clock.Utc.UtcDateTime, UpdatedAt = _clock.Utc.UtcDateTime });
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await Assign()).StatusCode);
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
        Assert.Equal(HttpStatusCode.Created, (await Assign("normal_user")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Assign("normal_user")).StatusCode);
        Assert.Single(await db.UserRoles.Where(x => x.UserId == _owner).ToListAsync());
        Assert.Equal(RoleApplicationStatus.Pending, (await db.RoleApplications.SingleAsync()).Status);
    }

    [Theory]
    [InlineData("admin", HttpStatusCode.Forbidden)]
    [InlineData("normal_user", HttpStatusCode.Conflict)]
    [InlineData("donor", HttpStatusCode.Conflict)]
    [InlineData("service_provider", HttpStatusCode.Conflict)]
    [InlineData("volunteer", HttpStatusCode.Conflict)]
    public async Task EveryRemovalIsBlockedAndAssignmentsRemainUnchanged(string role, HttpStatusCode expected)
    {
        using var db = new AranDbContext(_options);
        db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _roles[role], AssignedAt = _clock.Utc });
        await db.SaveChangesAsync();
        Authorize(_admin, "admin");
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(expected, (await _client.DeleteAsync(UserRoute() + "/" + _roles[role])).StatusCode);
        var remaining = Assert.Single(await db.UserRoles.AsNoTracking().Where(x => x.UserId == _owner).ToListAsync());
        Assert.Equal(_roles[role], remaining.RoleId);
        Assert.Equal(_clock.Utc, remaining.AssignedAt);
    }

    [Fact]
    public async Task SelfModificationAndAdminAssignmentAreForbidden()
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Assign(user: _admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assign("admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.DeleteAsync(UserRoute(_admin) + "/" + _roles["admin"])).StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"roleId\":null}")]
    [InlineData("{\"roleId\":\"invalid\"}")]
    [InlineData("{\"roleId\":\"00000000-0000-0000-0000-000000000000\"}")]
    public async Task InvalidRequestsAreRejected(string json)
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync(UserRoute(), new StringContent(json, System.Text.Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Theory]
    [InlineData("userId")]
    [InlineData("assignedAt")]
    [InlineData("status")]
    [InlineData("roleCode")]
    public async Task UnknownFieldsAreRejected(string field)
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(UserRoute(),
            new Dictionary<string, object> { ["roleId"] = _roles["donor"], [field] = "forged" })).StatusCode);
    }

    [Fact]
    public async Task MissingUsersRolesAndAssignmentsReturn404()
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(UserRoute(Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Assign(user: Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync(UserRoute(), new { roleId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(UserRoute() + "/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(UserRoute() + "/" + _roles["donor"])).StatusCode);
    }

    [Fact]
    public async Task TargetedWriteDoesNotFlushTrackedChanges()
    {
        using var db = new AranDbContext(_options);
        var user = (await db.Users.FindAsync(_other))!;
        user.AccountStatus = "suspended";
        await Service(db, _admin, "admin").AssignAsync(_owner, new AssignRoleRequest { RoleId = _roles["donor"] });
        Assert.Equal(EntityState.Modified, db.Entry(user).State);
        using var verification = new AranDbContext(_options);
        Assert.Equal("active", (await verification.Users.FindAsync(_other))!.AccountStatus);
        Assert.True(await verification.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task FailedInsertRollsBackTriggerSideEffectsAndReturnsSafeError()
    {
        using var db = new AranDbContext(_options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fail_assignment BEFORE INSERT ON user_roles BEGIN
                UPDATE users SET account_status='suspended';
                SELECT RAISE(FAIL, 'private trigger detail');
            END;
            """);
        Authorize(_admin, "admin");
        var response = await Assign();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("private trigger", await response.Content.ReadAsStringAsync());
        Assert.All(await db.Users.AsNoTracking().ToListAsync(), x => Assert.Equal("active", x.AccountStatus));
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task ConcurrentDuplicateRequestsProduceOnlyOneAssignment()
    {
        using var first = Client(_admin, "admin");
        using var second = Client(_admin, "admin");
        var results = await Task.WhenAll(
            Task.Run(() => first.PostAsJsonAsync(UserRoute(), new { roleId = _roles["donor"] })),
            Task.Run(() => second.PostAsJsonAsync(UserRoute(), new { roleId = _roles["donor"] })));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        using var db = new AranDbContext(_options);
        Assert.Single(await db.UserRoles.Where(x => x.UserId == _owner).ToListAsync());
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public void PostgreSqlConcurrencyErrorsReturnSafeConflict(string state)
    {
        var context = new ExceptionContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor(), new ModelStateDictionary()), [])
        { Exception = new PostgresException("private detail", "ERROR", "ERROR", state) };
        new RoleManagementExceptionAttribute().OnException(context);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(409, result.StatusCode);
        Assert.DoesNotContain("private", Assert.IsType<ProblemDetails>(result.Value).Title!);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task InvalidTrustedSubjectIsForbidden(string subject)
    {
        Authorize(_admin, "admin", subject: subject);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assign()).StatusCode);
    }

    [Fact]
    public async Task AssignmentPreservesExistingBasicRoleAndTimestamp()
    {
        using var db = new AranDbContext(_options);
        var original = _clock.Utc.AddYears(-1);
        db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _roles["normal_user"], AssignedAt = original });
        await db.SaveChangesAsync();
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Created, (await Assign()).StatusCode);
        Assert.Equal(original, (await db.UserRoles.AsNoTracking().SingleAsync(x => x.UserId == _owner && x.RoleId == _roles["normal_user"])).AssignedAt);
        Assert.Equal(2, await db.UserRoles.CountAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task AmbientTransactionIsRejectedWithoutFlushingOrCommittingIt()
    {
        using var db = new AranDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(db, _admin, "admin")
            .AssignAsync(_owner, new AssignRoleRequest { RoleId = _roles["donor"] }));
        Assert.Same(transaction, db.Database.CurrentTransaction);
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task DatabasePrimaryKeyRejectsDuplicateAssignments()
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Created, (await Assign()).StatusCode);
        using var db = new AranDbContext(_options);
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO user_roles(user_id,role_id,assigned_at) VALUES ({_owner},{_roles["donor"]},{_clock.Utc})"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task InvalidOrExpiredTokensAreUnauthorized(bool invalidSignature, bool expired)
    {
        Authorize(_admin, "admin", invalidSignature: invalidSignature, expired: expired);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assign()).StatusCode);
    }

    [Fact]
    public async Task WrongScopeCannotAuthorizeAdministrativeAccess()
    {
        Authorize(_admin, "admin", scope: "rescuelink");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(UserRoute())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assign()).StatusCode);
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        return connection;
    }

    private RoleManagementService Service(AranDbContext db, Guid user, string role = "normal_user")
    {
        var claims = new List<Claim> { new("sub", user.ToString()), new("role", role),
            new Claim("role_scopes", JsonSerializer.Serialize(new { roleCode = role, scope = "shared" })) };
        if (role == "admin")
        {
            var sid = Guid.NewGuid(); claims.Add(new Claim("sid", sid.ToString("D")));
            var now = _clock.GetUtcNow().UtcDateTime;
            using var sessionDb = new AranDbContext(_options);
            sessionDb.AdminSessions.Add(new AdminSession { SessionId = sid, UserId = user, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) });
            sessionDb.SaveChanges();
        }
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        return new(db, _clock, new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = principal } },
            _host.Services.GetRequiredService<IAuthorizationService>());
    }

    private HttpClient Client(Guid user, string role = "normal_user")
    {
        var client = _host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = Token(user, role);
        return client;
    }

    [Fact]
    public async Task DonorSelfActivationIsIdempotentAndLimitedToNormalUsers()
    {
        const string route = "/api/roles/donor/activate";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsync(route, null)).StatusCode);

        // Without the basic normal_user role the account cannot self-activate.
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync(route, null)).StatusCode);

        using (var db = new AranDbContext(_options))
        {
            db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _roles["normal_user"] });
            await db.SaveChangesAsync();
        }
        var first = await _client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var role = (await first.Content.ReadFromJsonAsync<AssignedRoleResponse>())!;
        Assert.Equal(("donor", "rescuelink"), (role.RoleCode, role.Scope));
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync(route, null)).StatusCode);
        using (var db = new AranDbContext(_options))
            Assert.Equal(1, await db.UserRoles.CountAsync(x => x.UserId == _owner && x.RoleId == _roles["donor"]));

        // Admin accounts are never turned into public donors.
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync(route, null)).StatusCode);
    }

    private void Authorize(Guid user, string role = "normal_user", bool invalidSignature = false, bool expired = false,
        string scope = "shared", string? subject = null)
        => _client.DefaultRequestHeaders.Authorization = Token(user, role, invalidSignature, expired, scope, subject);

    private AuthenticationHeaderValue Token(Guid user, string role, bool invalidSignature = false, bool expired = false,
        string scope = "shared", string? subject = null)
    {
        var claims = new Dictionary<string, object> { ["sub"] = subject ?? user.ToString(), ["role"] = new[] { role },
            ["role_scopes"] = new[] { new Dictionary<string, string> { ["roleCode"] = role, ["scope"] = scope } } };
        if (role == "admin")
        {
            var sid = Guid.NewGuid();
            claims["sid"] = sid.ToString("D");
            var now = _clock.GetUtcNow().UtcDateTime;
            using var db = new AranDbContext(_options);
            db.AdminSessions.Add(new AdminSession { SessionId = sid, UserId = user, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) });
            db.SaveChanges();
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "role-management-tests", Audience = "role-management-tests",
            Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-10), NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = expired ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(invalidSignature ? new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) : _key,
                SecurityAlgorithms.HmacSha256)
        });
        return new("Bearer", token);
    }

    private static void AssertPrivate(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.NoCache);
    }

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _anchor.Dispose();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}
