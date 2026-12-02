using System.ComponentModel.DataAnnotations;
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
using Aran.Api.Modules.NearFix.Providers;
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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

namespace Aran.UnitTests;

public sealed class RoleApplicationTests : IDisposable
{
    private const string Route = "/api/role-applications", AdminRoute = "/api/admin/role-applications";
    private readonly string _connectionString = $"Data Source=RoleApplications-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=10";
    private readonly SqliteConnection _anchor;
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly Guid _owner = Guid.NewGuid(), _other = Guid.NewGuid(), _admin = Guid.NewGuid();
    private readonly Dictionary<string, Guid> _roles = new();
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new();
    private readonly IHost _host;
    private readonly HttpClient _client;

    public RoleApplicationTests()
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
            services.AddRoleApplicationServices();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                    ValidateIssuer = true, ValidIssuer = "role-application-tests",
                    ValidateAudience = true, ValidAudience = "role-application-tests",
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                };
            });
            services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
            services.AddAuthorization(options => options.AddPolicy("SharedAdmin", policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared"))));
            services.AddControllers().AddApplicationPart(typeof(RoleApplicationsController).Assembly);
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).Start();
        _client = _host.GetTestClient();
    }

    [Theory]
    [InlineData("service_provider", "nearfix")]
    [InlineData("volunteer", "rescuelink")]
    public async Task CreateTrimsReasonUsesTrustedOwnerAndDoesNotAssignRole(string role, string scope)
    {
        Authorize(_owner);
        _client.DefaultRequestHeaders.Add("X-User-Id", _other.ToString());
        var response = await _client.PostAsJsonAsync(Route + $"?userId={_other}", new { roleCode = role, reason = "  Please consider my application.  ",
            specialization = role == "service_provider" ? "Plumber" : null, experienceYears = role == "service_provider" ? (int?)3 : null,
            serviceArea = role == "service_provider" ? "Colombo" : null, professionalDescription = role == "service_provider" ? "Repairs" : null });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertPrivate(response);
        var item = (await response.Content.ReadFromJsonAsync<RoleApplicationResponse>())!;
        Assert.EndsWith(item.ApplicationId.ToString(), response.Headers.Location!.ToString());
        Assert.Equal(role, item.RoleCode);
        Assert.Equal(scope, item.Scope);
        Assert.Equal("Pending", item.Status);
        Assert.Equal("Please consider my application.", item.Reason);
        Assert.Equal(_clock.Utc.UtcDateTime, item.CreatedAt);
        Assert.Equal(item.CreatedAt, item.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, item.CreatedAt.Kind);
        Assert.Null(item.ReviewedAt);
        using var db = new AranDbContext(_options);
        Assert.Equal(_owner, (await db.RoleApplications.SingleAsync()).UserId);
        Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == _owner));
        Assert.Empty(await db.Providers.ToListAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
        Assert.Empty(await db.Notifications.ToListAsync());
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("normal_user")]
    [InlineData("donor")]
    [InlineData("unknown")]
    [InlineData("SERVICE_PROVIDER")]
    [InlineData("")]
    public async Task IneligibleRolesAreRejected(string role)
    {
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Route, new { roleCode = role, reason = "Reason" })).StatusCode);
        using var db = new AranDbContext(_options);
        Assert.Empty(await db.RoleApplications.ToListAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    [InlineData("bad\0reason")]
    public async Task InvalidReasonsAreRejected(string? reason)
    {
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Route, new { roleCode = "volunteer", reason })).StatusCode);
    }

    [Fact]
    public async Task ReasonAndNotesLengthBoundariesAreEnforced()
    {
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "volunteer", reason = new string('a', 1001) })).StatusCode);
        var response = await _client.PostAsJsonAsync(Route, new { roleCode = "volunteer", reason = " " + new string('a', 1000) + " " });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<RoleApplicationResponse>())!.ApplicationId;
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await Review(id, "approve", new string('a', 1001))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Review(id, "reject", "bad\0notes")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Review(id, "reject", " " + new string('a', 1000) + " ")).StatusCode);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("inactive")]
    [InlineData("suspended")]
    [InlineData("missing")]
    public async Task ApplicationsRequireExistingActiveAccount(string state)
    {
        using (var db = new AranDbContext(_options))
        {
            if (state == "missing") await db.Users.Where(x => x.UserId == _owner).ExecuteDeleteAsync();
            else await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, state));
        }
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "volunteer", reason = "Reason" })).StatusCode);
        using var observer = new AranDbContext(_options);
        Assert.Empty(await observer.RoleApplications.ToListAsync());
    }

    [Fact]
    public async Task DuplicatePendingAndExistingAssignmentReturn409()
    {
        await Create();
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "volunteer", reason = "Again" })).StatusCode);
        using (var db = new AranDbContext(_options))
        {
            db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _roles["service_provider"] });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "service_provider", reason = "Again", specialization = "Plumber", experienceYears = 3,
                serviceArea = "Colombo", professionalDescription = "Repairs and maintenance" })).StatusCode);
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("withdraw")]
    public async Task ReapplicationPreservesTerminalHistory(string transition)
    {
        var original = await Create();
        if (transition == "reject") { Authorize(_admin, "admin"); Assert.Equal(HttpStatusCode.OK, (await Review(original.ApplicationId, "reject", "Please gain experience.")).StatusCode); }
        else { Authorize(_owner); Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsync($"{Route}/{original.ApplicationId}/withdraw", null)).StatusCode); }
        var next = await Create();
        Assert.NotEqual(original.ApplicationId, next.ApplicationId);
        using var db = new AranDbContext(_options);
        Assert.Equal(2, await db.RoleApplications.CountAsync());
        Assert.Equal(1, await db.RoleApplications.CountAsync(x => x.Status == RoleApplicationStatus.Pending));
        Assert.Equal(original.CreatedAt, (await db.RoleApplications.FindAsync(original.ApplicationId))!.CreatedAt);
    }

    [Theory]
    [InlineData("normal_user")]
    [InlineData("admin")]
    public async Task ApplicantEndpointsHaveNoAdministratorOwnershipBypass(string role)
    {
        var item = await Create();
        Authorize(_other, role);
        _client.DefaultRequestHeaders.Add("X-User-Id", _owner.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"{Route}/{item.ApplicationId}?userId={_owner}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PatchAsync($"{Route}/{item.ApplicationId}/withdraw", null)).StatusCode);
        var page = await _client.GetFromJsonAsync<RoleApplicationPage<RoleApplicationResponse>>($"{Route}/me?userId={_owner}");
        Assert.Empty(page!.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("mine")]
    [InlineData("detail")]
    [InlineData("withdraw")]
    [InlineData("list")]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task EveryEndpointRejectsMissingInvalidAndExpiredTokens(string action)
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(action, id)).StatusCode);
        Authorize(_admin, "admin", invalidSignature: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(action, id)).StatusCode);
        Authorize(_admin, "admin", expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(action, id)).StatusCode);
        Authorize(_admin, "admin", subject: "invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(action, id)).StatusCode);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task AdministrativeEndpointsRequireConsistentAdminScope(string action)
    {
        var id = (await Create()).ApplicationId;
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(action, id)).StatusCode);
        Authorize(_admin, "admin", scope: "nearfix");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(action, id)).StatusCode);
    }

    [Theory]
    [InlineData("approve", "suspended")]
    [InlineData("reject", "pending")]
    [InlineData("approve", "revoked")]
    [InlineData("reject", "revoked")]
    [InlineData("list", "revoked")]
    public async Task StaleAdministratorTokenCannotReviewOrList(string action, string state)
    {
        var id = (await Create()).ApplicationId;
        using (var db = new AranDbContext(_options))
        {
            if (state == "revoked") await db.UserRoles.Where(x => x.UserId == _admin).ExecuteDeleteAsync();
            else await db.Users.Where(x => x.UserId == _admin).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, state));
        }
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(action, id)).StatusCode);
        await AssertPending(id);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task AdministratorCannotReviewOwnApplication(string action)
    {
        var id = (await Create(_admin)).ApplicationId;
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(action, id)).StatusCode);
        await AssertPending(id);
    }

    [Theory]
    [InlineData("volunteer")]
    [InlineData("service_provider")]
    public async Task ApprovalAssignsRoleAtomicallyWithoutChangingOtherWorkflows(string role)
    {
        var item = await Create(role: role);
        _clock.Utc = _clock.Utc.AddHours(1);
        Authorize(_admin, "admin");
        var response = await Review(item.ApplicationId, "approve", "  Welcome.  ");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPrivate(response);
        var reviewed = (await response.Content.ReadFromJsonAsync<AdminRoleApplicationResponse>())!;
        Assert.Equal("Approved", reviewed.Status);
        Assert.Equal(_admin, reviewed.ReviewedBy);
        Assert.Equal("Welcome.", reviewed.ReviewNotes);
        Assert.Equal(item.CreatedAt, reviewed.CreatedAt);
        Assert.Equal(_clock.Utc.UtcDateTime, reviewed.ReviewedAt);
        Assert.Equal(reviewed.ReviewedAt, reviewed.UpdatedAt);
        using var db = new AranDbContext(_options);
        var assignment = await db.UserRoles.SingleAsync(x => x.UserId == _owner);
        Assert.Equal(_roles[role], assignment.RoleId);
        Assert.Equal(_clock.Utc, assignment.AssignedAt);
        Assert.Equal("active", (await db.Users.FindAsync(_owner))!.AccountStatus);
        Assert.Empty(await db.Providers.ToListAsync());
        Assert.Equal(role == "service_provider" ? 1 : 0, await db.AuditLogs.CountAsync());
        Assert.Empty(await db.Notifications.ToListAsync());
        Authorize(_owner);
        var ownerResponse = await _client.GetAsync($"{Route}/{item.ApplicationId}");
        var text = await ownerResponse.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.False(json.RootElement.TryGetProperty("reviewedBy", out _));
        Assert.False(json.RootElement.TryGetProperty("userId", out _));
        Assert.DoesNotContain(_admin.ToString(), text);
        Assert.DoesNotContain("password", text);
        Assert.DoesNotContain("@private.test", text);
        Assert.DoesNotContain("token", text);
        Assert.Contains("Welcome.", text);
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("inactive")]
    [InlineData("pending")]
    [InlineData("assigned")]
    public async Task ApprovalRechecksApplicantEligibility(string state)
    {
        var id = (await Create()).ApplicationId;
        using (var db = new AranDbContext(_options))
        {
            if (state == "assigned")
            {
                db.UserRoles.Add(new UserRole { UserId = _owner, RoleId = _roles["volunteer"] });
                await db.SaveChangesAsync();
            }
            else await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, state));
        }
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Conflict, (await Review(id, "approve")).StatusCode);
        await AssertPending(id);
    }

    [Fact]
    public async Task RoleApprovalPreservesExistingProviderVerificationAndAccountTimestamps()
    {
        using (var db = new AranDbContext(_options))
        {
            db.Providers.Add(new Provider { UserId = _owner, DisplayName = "Unverified provider",
                VerificationStatus = ProviderVerificationStatus.Pending });
            await db.SaveChangesAsync();
        }
        DateTimeOffset accountTimestamp;
        using (var db = new AranDbContext(_options)) accountTimestamp = (await db.Users.FindAsync(_owner))!.UpdatedAt;
        var id = (await Create(role: "service_provider")).ApplicationId;
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.OK, (await Review(id, "approve")).StatusCode);
        using var observer = new AranDbContext(_options);
        Assert.Equal(ProviderVerificationStatus.Pending, (await observer.Providers.SingleAsync()).VerificationStatus);
        Assert.Equal(accountTimestamp, (await observer.Users.FindAsync(_owner))!.UpdatedAt);
        Assert.Single(await observer.AuditLogs.ToListAsync());
        Assert.Empty(await observer.Notifications.ToListAsync());
    }

    [Fact]
    public async Task ApprovalRechecksRoleScopeAndTerminalHistoryProtectsReviewerDeletion()
    {
        var first = (await Create()).ApplicationId;
        using (var db = new AranDbContext(_options))
        {
            await db.Roles.Where(x => x.RoleCode == "donor").ExecuteDeleteAsync();
            await db.Roles.Where(x => x.RoleId == _roles["volunteer"]).ExecuteUpdateAsync(s => s.SetProperty(x => x.RoleCode, "donor"));
        }
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Conflict, (await Review(first, "approve")).StatusCode);
        await AssertPending(first);
        Assert.Equal(HttpStatusCode.OK, (await Review(first, "reject", "This role is no longer eligible.")).StatusCode);
        using var observer = new AranDbContext(_options);
        await Assert.ThrowsAsync<SqliteException>(() => observer.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE user_id={_admin}"));
        Assert.Equal(RoleApplicationStatus.Rejected, (await observer.RoleApplications.FindAsync(first))!.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RejectionRequiresApplicantVisibleFeedback(string? notes)
    {
        var id = (await Create()).ApplicationId;
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await Review(id, "reject", notes)).StatusCode);
        await AssertPending(id);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("withdraw")]
    public async Task EveryTerminalStateRejectsAllFurtherTransitions(string first)
    {
        var id = (await Create()).ApplicationId;
        Authorize(first == "withdraw" ? _owner : _admin, first == "withdraw" ? "normal_user" : "admin");
        Assert.Equal(HttpStatusCode.OK, (await Send(first, id)).StatusCode);
        foreach (var next in new[] { "approve", "reject", "withdraw" })
        {
            Authorize(next == "withdraw" ? _owner : _admin, next == "withdraw" ? "normal_user" : "admin");
            Assert.Equal(HttpStatusCode.Conflict, (await Send(next, id)).StatusCode);
        }
        using var db = new AranDbContext(_options);
        Assert.Equal(first == "approve" ? 1 : 0, await db.UserRoles.CountAsync(x => x.UserId == _owner));
        var stored = (await db.RoleApplications.FindAsync(id))!;
        if (first == "withdraw") { Assert.Null(stored.ReviewedBy); Assert.Null(stored.ReviewedAt); Assert.Null(stored.ReviewNotes); }
    }

    [Theory]
    [InlineData("create", "userId")]
    [InlineData("create", "roleId")]
    [InlineData("create", "status")]
    [InlineData("create", "createdAt")]
    [InlineData("create", "reviewedBy")]
    [InlineData("approve", "userId")]
    [InlineData("approve", "reviewedBy")]
    [InlineData("reject", "updatedAt")]
    [InlineData("reject", "status")]
    public async Task UnknownRequestFieldsAreRejected(string action, string field)
    {
        var id = (await Create()).ApplicationId;
        Authorize(_admin, "admin");
        var body = action == "create" ? new Dictionary<string, object?> { ["roleCode"] = "service_provider", ["reason"] = "Reason" }
            : new Dictionary<string, object?> { ["reviewNotes"] = "Feedback" };
        body[field] = _other.ToString();
        var response = action == "create" ? await _client.PostAsJsonAsync(Route, body)
            : await _client.PatchAsync($"{AdminRoute}/{id}/{action}", JsonContent.Create(body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPending(id);
    }

    [Fact]
    public async Task WithdrawalRejectsBodyAndMissingIdsDoNotRevealOtherApplications()
    {
        var id = (await Create()).ApplicationId;
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PatchAsync($"{Route}/{id}/withdraw", JsonContent.Create(new { status = "Approved" }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{Route}/{Guid.Empty}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{Route}/invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"{Route}/{Guid.NewGuid()}")).StatusCode);
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.NotFound, (await Review(Guid.NewGuid(), "approve")).StatusCode);
        await AssertPending(id);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=1000001")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("status=Unknown")]
    [InlineData("status=1")]
    [InlineData("page=bad")]
    public async Task BothListsValidatePaginationAndStatus(string query)
    {
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{Route}/me?{query}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{AdminRoute}?{query}")).StatusCode);
    }

    [Fact]
    public async Task ListsArePrivateFilteredAndDeterministicallyPaginated()
    {
        var first = await Create();
        Authorize(_owner);
        await _client.PatchAsync($"{Route}/{first.ApplicationId}/withdraw", null);
        var second = await Create();
        var third = await Create(role: "service_provider");
        await Create(_other);
        Authorize(_owner);
        var expected = new[] { first.ApplicationId, second.ApplicationId, third.ApplicationId }.OrderByDescending(x => x.ToString(), StringComparer.Ordinal).ToArray();
        var response = await _client.GetAsync(Route + "/me?pageSize=2");
        AssertPrivate(response);
        var page = (await response.Content.ReadFromJsonAsync<RoleApplicationPage<RoleApplicationResponse>>())!;
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(expected.Take(2), page.Items.Select(x => x.ApplicationId));
        var next = await _client.GetFromJsonAsync<RoleApplicationPage<RoleApplicationResponse>>(Route + "/me?pageSize=2&page=2");
        Assert.Equal(expected.Skip(2), next!.Items.Select(x => x.ApplicationId));
        var filtered = await _client.GetFromJsonAsync<RoleApplicationPage<RoleApplicationResponse>>(Route + "/me?status=Pending");
        Assert.Equal(2, filtered!.TotalCount);
        Assert.DoesNotContain(first.ApplicationId, filtered.Items.Select(x => x.ApplicationId));
        Authorize(_admin, "admin");
        var adminResponse = await _client.GetAsync(AdminRoute + "?status=Pending");
        AssertPrivate(adminResponse);
        var all = (await adminResponse.Content.ReadFromJsonAsync<RoleApplicationPage<AdminRoleApplicationResponse>>())!;
        Assert.Equal(3, all.TotalCount);
        Assert.Contains(all.Items, x => x.UserId == _other);
    }

    [Fact]
    public async Task AssignmentFailureRollsBackReviewAndDoesNotExposeDatabaseDetails()
    {
        var id = (await Create()).ApplicationId;
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_assignment BEFORE INSERT ON user_roles BEGIN SELECT RAISE(ABORT, 'private failure details'); END;");
        Authorize(_admin, "admin");
        var response = await Review(id, "approve");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("private failure details", await response.Content.ReadAsStringAsync());
        await AssertPending(id);
        using var observer = new AranDbContext(_options);
        Assert.False(await observer.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task LateDuplicateAssignmentRollsBackApproval()
    {
        var id = (await Create()).ApplicationId;
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER concurrent_assignment AFTER UPDATE OF status ON role_applications
                WHEN NEW.status = 'Approved'
                BEGIN INSERT INTO user_roles(user_id, role_id, assigned_at) VALUES(NEW.user_id, NEW.role_id, CURRENT_TIMESTAMP); END;
                """);
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.Conflict, (await Review(id, "approve")).StatusCode);
        await AssertPending(id);
        using var observer = new AranDbContext(_options);
        Assert.False(await observer.UserRoles.AnyAsync(x => x.UserId == _owner));
    }

    [Fact]
    public async Task OperationsNeverFlushUnrelatedTrackedChanges()
    {
        using var db = new AranDbContext(_options);
        (await db.Users.FindAsync(_owner))!.AccountStatus = "suspended";
        db.UserProfiles.Add(new UserProfile { UserId = _owner, DisplayName = "Staged only" });
        var application = await Service(db, _owner).CreateAsync(new() { RoleCode = "volunteer", Reason = "Reason" });
        await Service(db, _admin, "admin").ApproveAsync(application.ApplicationId, new() { ReviewNotes = "Approved" });
        using var observer = new AranDbContext(_options);
        Assert.Equal("active", (await observer.Users.FindAsync(_owner))!.AccountStatus);
        Assert.Empty(await observer.UserProfiles.ToListAsync());
        Assert.Equal(RoleApplicationStatus.Approved, (await observer.RoleApplications.SingleAsync()).Status);
        Assert.Equal(EntityState.Added, db.Entry(db.UserProfiles.Local.Single()).State);
    }

    [Fact]
    public async Task DirectServiceCallsValidateIdentityPolicyAndInput()
    {
        using var db = new AranDbContext(_options);
        var id = (await Create()).ApplicationId;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(db, _owner).ApproveAsync(id, new()));
        await Assert.ThrowsAsync<ValidationException>(() => Service(db, _owner).CreateAsync(new() { RoleCode = "admin", Reason = "Reason" }));
        await Assert.ThrowsAsync<ValidationException>(() => Service(db, _owner).GetMineAsync(new RoleApplicationQuery { PageSize = 101 }));
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _owner.ToString()), new Claim("sub", _other.ToString())], "test"))
        } };
        var ambiguous = new RoleApplicationService(db, _clock, accessor, _host.Services.GetRequiredService<IAuthorizationService>());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ambiguous.GetMineAsync(id));
        accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _owner.ToString())]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ambiguous.WithdrawAsync(id));
        await AssertPending(id);
    }

    [Fact]
    public async Task CancelledMutationsDoNotPersist()
    {
        var id = (await Create()).ApplicationId;
        using var db = new AranDbContext(_options);
        var cancellation = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(db, _admin, "admin").ApproveAsync(id, new(), cancellation));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(db, _owner).WithdrawAsync(id, cancellation));
        await AssertPending(id);
    }

    [Fact]
    public async Task SimultaneousSubmissionsHaveOneWinner()
    {
        using var first = Client(_owner);
        using var second = Client(_owner);
        var results = await Task.WhenAll(Task.Run(() => first.PostAsJsonAsync(Route, new { roleCode = "volunteer", reason = "First" })),
            Task.Run(() => second.PostAsJsonAsync(Route, new { roleCode = "volunteer", reason = "Second" })));
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, results.Select(x => x.StatusCode).Order());
        using var db = new AranDbContext(_options);
        Assert.Single(await db.RoleApplications.ToListAsync());
    }

    [Theory]
    [InlineData("approve", "approve")]
    [InlineData("approve", "reject")]
    [InlineData("approve", "withdraw")]
    [InlineData("reject", "withdraw")]
    public async Task SimultaneousTransitionsHaveOneWinnerAndConsistentAssignment(string firstAction, string secondAction)
    {
        var id = (await Create()).ApplicationId;
        using var first = Client(firstAction == "withdraw" ? _owner : _admin, firstAction == "withdraw" ? "normal_user" : "admin");
        using var second = Client(secondAction == "withdraw" ? _owner : _admin, secondAction == "withdraw" ? "normal_user" : "admin");
        Task<HttpResponseMessage> Run(HttpClient client, string action) => action == "withdraw"
            ? client.PatchAsync($"{Route}/{id}/withdraw", null)
            : client.PatchAsync($"{AdminRoute}/{id}/{action}", JsonContent.Create(new { reviewNotes = "Feedback" }));
        var results = await Task.WhenAll(Task.Run(() => Run(first, firstAction)), Task.Run(() => Run(second, secondAction)));
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, results.Select(x => x.StatusCode).Order());
        using var db = new AranDbContext(_options);
        var application = await db.RoleApplications.SingleAsync();
        Assert.NotEqual(RoleApplicationStatus.Pending, application.Status);
        Assert.Equal(application.Status == RoleApplicationStatus.Approved ? 1 : 0, await db.UserRoles.CountAsync(x => x.UserId == _owner));
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public void PostgreSqlSerializationAndDeadlockConflictsAreSafe409(string sqlState)
    {
        var context = new ExceptionContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor(), new ModelStateDictionary()), [])
        { Exception = new PostgresException("private SQL details", "ERROR", "ERROR", sqlState) };
        new RoleApplicationExceptionAttribute().OnException(context);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(409, result.StatusCode);
        Assert.DoesNotContain("private", Assert.IsType<ProblemDetails>(result.Value).Title!);
    }

    [Fact]
    public async Task DatabaseEnforcesPendingUniquenessHistoryForeignKeysAndReviewConsistency()
    {
        var id = (await Create()).ApplicationId;
        using var db = new AranDbContext(_options);
        var duplicate = Guid.NewGuid();
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO role_applications(application_id,user_id,role_id,reason,status,created_at,updated_at)
            SELECT {duplicate},user_id,role_id,reason,status,created_at,updated_at FROM role_applications WHERE application_id={id}
            """));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE role_applications SET status='Approved'"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE role_applications SET status='Other'"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE role_applications SET reason=' '"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE role_applications SET reason={new string('a',1001)}"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE user_id={_owner}"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM roles WHERE role_id={_roles["volunteer"]}"));
        await AssertPending(id);
    }

    [Fact]
    public void PostgreSqlRoleApplicationModelHasOnlyApprovedColumnsConstraintsAndIndexes()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseNpgsql().Options);
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(RoleApplication))!;
        Assert.Equal("public", entity.GetSchema());
        Assert.Equal("role_applications", entity.GetTableName());
        Assert.Equal(new[] { "application_id", "created_at", "provider_description", "provider_experience_years", "provider_service_area", "provider_specialization", "reason", "review_notes", "reviewed_at", "reviewed_by", "role_id", "status", "updated_at", "user_id" },
            entity.GetProperties().Select(x => x.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.Equal(3, entity.GetForeignKeys().Count());
        Assert.All(entity.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Equal(6, entity.GetCheckConstraints().Count());
        Assert.Equal(5, entity.GetIndexes().Count());
        var pending = Assert.Single(entity.GetIndexes(), x => x.IsUnique);
        Assert.Equal("status = 'Pending'", pending.GetFilter());
        Assert.Equal(new[] { "UserId", "RoleId" }, pending.Properties.Select(x => x.Name));
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        return connection;
    }

    private async Task<RoleApplicationResponse> Create(Guid? applicant = null, string role = "volunteer")
    {
        Authorize(applicant ?? _owner);
        var response = await _client.PostAsJsonAsync(Route, new { roleCode = role, reason = "Reason",
            specialization = role == "service_provider" ? "Plumber" : null,
            experienceYears = role == "service_provider" ? (int?)3 : null,
            serviceArea = role == "service_provider" ? "Colombo" : null,
            professionalDescription = role == "service_provider" ? "Repairs and maintenance" : null });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleApplicationResponse>())!;
    }

    [Fact]
    public async Task ProviderProfessionalDetailsRequireAllFields()
    {
        Authorize(_owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "service_provider", reason = "I offer repairs" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Route,
            new { roleCode = "service_provider", reason = "I offer repairs", specialization = "Plumber",
                experienceYears = -1, serviceArea = "Colombo", professionalDescription = "Repairs" })).StatusCode);
    }

    [Fact]
    public async Task ProviderApplicationDetailsReviewAndStatusKeepIdentityApprovalSeparate()
    {
        var item = await Create(role: "service_provider");
        Assert.Equal("Plumber", item.Specialization);
        Assert.Equal(3, item.ExperienceYears);
        var pending = await _client.GetFromJsonAsync<ProviderOnboardingStatus>(Route + "/provider-status");
        Assert.Equal("Pending", pending!.ApplicationStatus);
        Assert.False(pending.ProviderAccessEnabled);
        Assert.False(pending.NicSubmissionAvailable);
        Authorize(_admin, "admin");
        var detail = await _client.GetFromJsonAsync<AdminRoleApplicationResponse>($"{AdminRoute}/{item.ApplicationId}");
        Assert.Equal(_owner, detail!.UserId);
        Assert.Equal("Colombo", detail.ServiceArea);
        var list = await _client.GetFromJsonAsync<RoleApplicationPage<AdminRoleApplicationResponse>>(AdminRoute + "?status=Pending&roleCode=service_provider");
        Assert.Single(list!.Items);
        Assert.Equal(HttpStatusCode.OK, (await Review(item.ApplicationId, "approve", "Professional role approved; identity review remains pending.")).StatusCode);
        Authorize(_owner);
        var approved = await _client.GetFromJsonAsync<ProviderOnboardingStatus>(Route + "/provider-status");
        Assert.Equal("Approved", approved!.ApplicationStatus);
        Assert.Equal("Pending", approved.IdentityVerificationStatus);
        Assert.False(approved.ProviderAccessEnabled);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"{AdminRoute}/{item.ApplicationId}")).StatusCode);
    }

    [Fact]
    public async Task ProviderRejectionIsVisibleAndAuditedWithoutPersonalDetails()
    {
        var item = await Create(role: "service_provider");
        Authorize(_admin, "admin");
        Assert.Equal(HttpStatusCode.OK, (await Review(item.ApplicationId, "reject", "Please provide more professional detail.")).StatusCode);
        Authorize(_owner);
        var status = await _client.GetFromJsonAsync<ProviderOnboardingStatus>(Route + "/provider-status");
        Assert.Equal("Rejected", status!.ApplicationStatus);
        Assert.False(status.ProviderAccessEnabled);
        using var db = new AranDbContext(_options);
        var audit = Assert.Single(await db.AuditLogs.ToListAsync());
        Assert.Contains("Rejected", audit.NewValues!);
        Assert.DoesNotContain("Colombo", audit.NewValues!);
        Assert.DoesNotContain("Plumber", audit.NewValues!);
    }

    private Task<HttpResponseMessage> Review(Guid id, string action, string? notes = null)
        => _client.PatchAsync($"{AdminRoute}/{id}/{action}", JsonContent.Create(new { reviewNotes = notes }));

    private Task<HttpResponseMessage> Send(string action, Guid id) => action switch
    {
        "create" => _client.PostAsJsonAsync(Route, new { roleCode = "volunteer", reason = "Reason" }),
        "mine" => _client.GetAsync(Route + "/me"),
        "detail" => _client.GetAsync($"{Route}/{id}"),
        "withdraw" => _client.PatchAsync($"{Route}/{id}/withdraw", null),
        "list" => _client.GetAsync(AdminRoute),
        _ => Review(id, action, "Feedback")
    };

    private async Task AssertPending(Guid id)
    {
        using var db = new AranDbContext(_options);
        var application = (await db.RoleApplications.FindAsync(id))!;
        Assert.Equal(RoleApplicationStatus.Pending, application.Status);
        Assert.Null(application.ReviewedAt);
        Assert.Null(application.ReviewedBy);
        Assert.Null(application.ReviewNotes);
        Assert.Equal(application.CreatedAt, application.UpdatedAt);
    }

    private RoleApplicationService Service(AranDbContext db, Guid user, string role = "normal_user")
    {
        var claims = new List<Claim> { new("sub", user.ToString()), new("role", role),
            new("role_scopes", JsonSerializer.Serialize(new { roleCode = role, scope = "shared" })) };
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
            Issuer = "role-application-tests", Audience = "role-application-tests",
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
