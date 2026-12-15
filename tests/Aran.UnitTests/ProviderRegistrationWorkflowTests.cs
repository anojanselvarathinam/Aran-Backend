using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

/// <summary>
/// End-to-end provider workflow over HTTP against an isolated in-memory SQLite database:
/// Flutter registration, the Angular Admin queue and Approve/Reject/Block actions, and
/// Flutter customer discovery. Request bodies and response fields mirror what the Angular
/// Admin Panel and the Flutter app send and read, so a contract change fails here.
/// </summary>
public sealed class ProviderRegistrationWorkflowTests : IDisposable
{
    private const string Issuer = "provider-workflow-tests";
    private const string AdminApplications = "/api/admin/role-applications";
    // Exactly the query the Angular NearFix Providers page sends for its verification queue.
    private const string AngularPendingQueue = AdminApplications + "?roleCode=service_provider&status=Pending&page=1&pageSize=100";

    private readonly string _connectionString = $"Data Source=ProviderWorkflow-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=10";
    private readonly SqliteConnection _anchor;
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly CapturingEmailSender _mail = new();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly Guid _electrical = Guid.NewGuid(), _plumbing = Guid.NewGuid();
    private readonly IHost _host;

    public ProviderRegistrationWorkflowTests()
    {
        _anchor = Open();
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_anchor)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
            var adminRole = Guid.NewGuid();
            db.Roles.AddRange(
                new Role { RoleId = adminRole, RoleCode = "admin", Scope = "shared" },
                new Role { RoleId = Guid.NewGuid(), RoleCode = "normal_user", Scope = "shared" },
                new Role { RoleId = Guid.NewGuid(), RoleCode = "service_provider", Scope = "nearfix" },
                new Role { RoleId = Guid.NewGuid(), RoleCode = "volunteer", Scope = "rescuelink" },
                new Role { RoleId = Guid.NewGuid(), RoleCode = "donor", Scope = "rescuelink" });
            db.Users.Add(new User { UserId = _admin, LoginIdentifier = "admin@workflow.test", NormalizedLoginIdentifier = "admin@workflow.test",
                AccountStatus = "active", Credential = new UserCredential { PasswordHash = "synthetic-admin-hash" } });
            db.UserRoles.Add(new UserRole { UserId = _admin, RoleId = adminRole });
            // The production categories the Flutter specialization options map to.
            db.ServiceCategories.AddRange(
                new ServiceCategory { CategoryId = _electrical, Name = "Electrical", IsActive = true },
                new ServiceCategory { CategoryId = _plumbing, Name = "Plumbing", IsActive = true });
            db.SaveChanges();
        }

        _host = new HostBuilder().UseEnvironment(Environments.Development).ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddScoped(_ => Open());
                services.AddDbContext<AranDbContext>((provider, options) => options.UseSqlite(provider.GetRequiredService<SqliteConnection>())
                    .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddSingleton<IEmailSender>(_mail);
                services.AddSingleton<PasswordHashingService>();
                services.AddSingleton<IEmailOtpService>(new EmailOtpService(Options.Create(new OtpOptions
                    { HashingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })));
                services.AddScoped<IRegistrationService, RegistrationService>();
                services.AddRoleApplicationServices();
                services.AddProviderServices();
                services.AddServiceDiscoveryServices();
                services.RemoveAll<IPrivateNicStorage>();
                services.AddSingleton<IPrivateNicStorage>(new InMemoryNicStorage());
                // Background lifecycle workers are not part of this request workflow.
                services.RemoveAll<IHostedService>();
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                        ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = Issuer,
                        ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                        ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                    };
                });
                services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
                services.AddAuthorization(options =>
                {
                    options.AddPolicy("SharedAdmin", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared")));
                    options.AddPolicy("SharedNormalUser", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("normal_user", "shared")));
                    options.AddPolicy("NearFixServiceProvider", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));
                });
                services.AddControllers().AddApplicationPart(typeof(RoleApplicationsController).Assembly);
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
    }

    [Fact]
    public async Task RegisteredProviderReachesAdminQueueAndIsDiscoverableInItsCategoryOnlyAfterApproval()
    {
        // 1. Flutter registration with provider details creates the account, profile and pending application.
        var registered = await Register("provider.one@workflow.test", "Nimal Perera", "electrical");
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var userId = await UserId("provider.one@workflow.test");
        await using (var db = Db())
        {
            Assert.Equal("pending", (await db.Users.SingleAsync(x => x.UserId == userId)).AccountStatus);
            var profile = await db.UserProfiles.SingleAsync(x => x.UserId == userId);
            Assert.Equal("Nimal Perera", profile.DisplayName);
            var application = await db.RoleApplications.Include(x => x.Role).SingleAsync(x => x.UserId == userId);
            Assert.Equal(("service_provider", "nearfix"), (application.Role.RoleCode, application.Role.Scope));
            Assert.Equal(RoleApplicationStatus.Pending, application.Status);
            Assert.Equal("electrical", application.Specialization);
            Assert.Equal(3, application.ExperienceYears);
            Assert.Equal("Colombo", application.ServiceArea);
            Assert.Empty(await db.Providers.Where(x => x.UserId == userId).ToListAsync());
        }

        // 2. The Angular queue receives it with every field the page reads.
        using var admin = Client(_admin, ("admin", "shared"));
        var queue = await ReadJson(await admin.GetAsync(AngularPendingQueue));
        Assert.Equal(1, queue.GetProperty("page").GetInt32());
        Assert.Equal(100, queue.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, queue.GetProperty("totalCount").GetInt64());
        var item = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal(userId.ToString(), item.GetProperty("userId").GetString());
        Assert.Equal("nearfix", item.GetProperty("scope").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal("Nimal Perera", item.GetProperty("applicantName").GetString());
        Assert.Equal("+94771234567", item.GetProperty("applicantMobile").GetString());
        Assert.Equal("provider.one@workflow.test", item.GetProperty("applicantEmail").GetString());
        Assert.Equal("electrical", item.GetProperty("specialization").GetString());
        Assert.Equal("Colombo", item.GetProperty("serviceArea").GetString());
        Assert.Equal(3, item.GetProperty("experienceYears").GetInt32());
        Assert.Equal("Wiring, switches and repairs", item.GetProperty("professionalDescription").GetString());
        Assert.Equal(JsonValueKind.String, item.GetProperty("createdAt").ValueKind);
        var applicationId = Guid.Parse(item.GetProperty("applicationId").GetString()!);

        // 3. Before email verification the approval is refused with an actionable message.
        var early = await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains("not verified their email", await early.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await VerifyOtp("provider.one@workflow.test")).StatusCode);

        // 4. Only an authenticated, persisted Admin may review.
        using (var anonymous = _host.GetTestClient())
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await anonymous.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        using (var applicant = Client(userId, ("normal_user", "shared")))
            Assert.Equal(HttpStatusCode.Forbidden,
                (await applicant.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        using (var forged = Client(userId, ("admin", "shared")))
            Assert.Equal(HttpStatusCode.Forbidden,
                (await forged.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);

        // 5. Pending providers never reach customer discovery.
        Assert.Empty(await Search(_electrical));

        // 6. Approve exactly as the Angular page does (PATCH with an empty body).
        var approved = await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var approvedBody = await ReadJson(approved);
        Assert.Equal(applicationId.ToString(), approvedBody.GetProperty("applicationId").GetString());
        Assert.Equal("Approved", approvedBody.GetProperty("status").GetString());
        Guid providerId;
        await using (var db = Db())
        {
            Assert.True(await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix"));
            var provider = await db.Providers.Include(x => x.Categories).SingleAsync(x => x.UserId == userId);
            Assert.Equal(ProviderVerificationStatus.Verified, provider.VerificationStatus);
            Assert.True(provider.IsActive);
            Assert.False(provider.IsAvailable);
            Assert.Equal(_electrical, Assert.Single(provider.Categories).CategoryId);
            providerId = provider.ProviderId;
            var audit = Assert.Single(await db.AuditLogs.Where(x => x.EntityId == userId).ToListAsync());
            Assert.Equal(_admin, audit.ActorUserId);
            Assert.Contains("Approved", audit.NewValues!);
            Assert.Contains(applicationId.ToString(), audit.NewValues!);
        }
        Assert.Empty((await ReadJson(await admin.GetAsync(AngularPendingQueue))).GetProperty("items").EnumerateArray());

        // 7. The approved provider's app unlocks the provider dashboard.
        using var providerApp = Client(userId, ("normal_user", "shared"), ("service_provider", "nearfix"));
        var status = await ReadJson(await providerApp.GetAsync("/api/role-applications/provider-status"));
        Assert.Equal("Approved", status.GetProperty("applicationStatus").GetString());
        Assert.True(status.GetProperty("providerAccessEnabled").GetBoolean());

        // 8. An approved provider is listed in their category straight away (Offline until they go
        // online), and only there; category counts still count only providers who can take work.
        Assert.Equal(new[] { providerId }, await Search(_electrical));
        Assert.Equal(0, (await ReadJson(await _host.GetTestClient().GetAsync("/api/service-discovery/categories")))
            .EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Electrical").GetProperty("eligibleProviderCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK,
            (await providerApp.PutAsJsonAsync("/api/providers/me/availability", new { status = "Available" })).StatusCode);
        Assert.Equal(new[] { providerId }, await Search(_electrical));
        Assert.Empty(await Search(_plumbing));
        var categories = (await ReadJson(await _host.GetTestClient().GetAsync("/api/service-discovery/categories"))).EnumerateArray().ToArray();
        Assert.Equal(1, categories.Single(x => x.GetProperty("name").GetString() == "Electrical").GetProperty("eligibleProviderCount").GetInt32());
        Assert.Equal(0, categories.Single(x => x.GetProperty("name").GetString() == "Plumbing").GetProperty("eligibleProviderCount").GetInt32());

        // 9. Angular "Block Provider" removes the provider from customer search and is audited.
        var blocked = await admin.PatchAsync($"/api/admin/nearfix/providers/{userId}/block",
            JsonContent.Create(new { reason = "Repeated customer complaints" }));
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.Equal("Blocked", (await ReadJson(blocked)).GetProperty("status").GetString());
        Assert.Empty(await Search(_electrical));
        await using (var db = Db())
        {
            var provider = await db.Providers.SingleAsync(x => x.ProviderId == providerId);
            Assert.False(provider.IsActive);
            Assert.Equal(ProviderVerificationStatus.Rejected, provider.VerificationStatus);
            Assert.Equal("Administrative", provider.DeactivationReason);
            var audit = Assert.Single(await db.AuditLogs.Where(x => x.EntityId == providerId).ToListAsync());
            Assert.Equal(_admin, audit.ActorUserId);
            Assert.Contains("\"Verified\"", audit.OldValues!);
            Assert.Contains("\"Rejected\"", audit.NewValues!);
            Assert.Contains("\"isActive\":false", audit.NewValues!);
            Assert.DoesNotContain("complaints", audit.NewValues!);
        }
        using (var providerAfterBlock = Client(userId, ("normal_user", "shared"), ("service_provider", "nearfix")))
            Assert.False((await ReadJson(await providerAfterBlock.GetAsync("/api/role-applications/provider-status")))
                .GetProperty("providerAccessEnabled").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsync($"/api/admin/nearfix/providers/{userId}/block",
            JsonContent.Create(new { reason = "Again" }))).StatusCode);
    }

    [Fact]
    public async Task RejectedProviderLeavesTheQueueIsAuditedAndNeverDiscoverable()
    {
        Assert.Equal(HttpStatusCode.Created, (await Register("provider.two@workflow.test", "Kamal Silva", "plumbing")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyOtp("provider.two@workflow.test")).StatusCode);
        var userId = await UserId("provider.two@workflow.test");
        using var admin = Client(_admin, ("admin", "shared"));
        var applicationId = Guid.Parse(Assert.Single((await ReadJson(await admin.GetAsync(AngularPendingQueue)))
            .GetProperty("items").EnumerateArray()).GetProperty("applicationId").GetString()!);

        // Angular sends the typed reason as reviewNotes; a rejection without one is refused.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PatchAsync($"{AdminApplications}/{applicationId}/reject", JsonContent.Create(new { reviewNotes = "  " }))).StatusCode);
        var rejected = await admin.PatchAsync($"{AdminApplications}/{applicationId}/reject",
            JsonContent.Create(new { reviewNotes = "Please add details of your plumbing experience." }));
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var body = await ReadJson(rejected);
        Assert.Equal(applicationId.ToString(), body.GetProperty("applicationId").GetString());
        Assert.Equal("Rejected", body.GetProperty("status").GetString());

        Assert.Empty((await ReadJson(await admin.GetAsync(AngularPendingQueue))).GetProperty("items").EnumerateArray());
        await using (var db = Db())
        {
            Assert.False(await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.RoleCode == "service_provider"));
            Assert.Empty(await db.Providers.Where(x => x.UserId == userId).ToListAsync());
            var audit = Assert.Single(await db.AuditLogs.Where(x => x.EntityId == userId).ToListAsync());
            Assert.Equal(_admin, audit.ActorUserId);
            Assert.Contains("Rejected", audit.NewValues!);
        }
        Assert.Empty(await Search(_plumbing));
        // A rejected application cannot be approved afterwards.
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
    }

    [Fact]
    public async Task SubmittedNicMustBeApprovedBeforeTheProviderAndIsNeverBypassed()
    {
        Assert.Equal(HttpStatusCode.Created, (await Register("provider.three@workflow.test", "Sunil Fernando", "electrical")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyOtp("provider.three@workflow.test")).StatusCode);
        var userId = await UserId("provider.three@workflow.test");
        var applicationId = await ApplicationId(userId);
        using var applicant = Client(userId, ("normal_user", "shared"));
        await SubmitNic(applicant, applicationId);

        using var admin = Client(_admin, ("admin", "shared"));
        var refused = await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("NIC", await refused.Content.ReadAsStringAsync());
        await using (var db = Db())
            Assert.Equal(RoleApplicationStatus.Pending, (await db.RoleApplications.SingleAsync(x => x.ApplicationId == applicationId)).Status);

        // The Angular page approves the NIC first, then the provider.
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"{AdminApplications}/{applicationId}/identity/approve", JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        var status = await ReadJson(await applicant.GetAsync("/api/role-applications/provider-status"));
        Assert.Equal("Approved", status.GetProperty("identityVerificationStatus").GetString());
        Assert.True(status.GetProperty("providerAccessEnabled").GetBoolean());
    }

    [Theory]
    [InlineData("identity/reject")]
    [InlineData("identity/correction")]
    public async Task RejectedOrCorrectionRequiredNicBlocksProviderApproval(string identityDecision)
    {
        Assert.Equal(HttpStatusCode.Created, (await Register("provider.four@workflow.test", "Ruwan Jayasuriya", "plumbing")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyOtp("provider.four@workflow.test")).StatusCode);
        var userId = await UserId("provider.four@workflow.test");
        var applicationId = await ApplicationId(userId);
        using (var applicant = Client(userId, ("normal_user", "shared"))) await SubmitNic(applicant, applicationId);
        using var admin = Client(_admin, ("admin", "shared"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"{AdminApplications}/{applicationId}/{identityDecision}",
            JsonContent.Create(new { reviewNotes = "The NIC photo is unreadable." }))).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        await using var db = Db();
        Assert.Equal(RoleApplicationStatus.Pending, (await db.RoleApplications.SingleAsync(x => x.ApplicationId == applicationId)).Status);
        Assert.Empty(await db.Providers.Where(x => x.UserId == userId).ToListAsync());
        Assert.Empty(await Search(_plumbing));
    }

    [Fact]
    public async Task UnsubmittedNicDraftDoesNotBlockApprovalOrProviderAccess()
    {
        Assert.Equal(HttpStatusCode.Created, (await Register("provider.five@workflow.test", "Asha Kumari", "electrical")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyOtp("provider.five@workflow.test")).StatusCode);
        var userId = await UserId("provider.five@workflow.test");
        var applicationId = await ApplicationId(userId);
        using var applicant = Client(userId, ("normal_user", "shared"));
        // Only one side uploaded and never submitted: an incomplete upload is treated as no NIC.
        Assert.Equal(HttpStatusCode.OK, (await Upload(applicant, applicationId, "front", SyntheticPng(1))).StatusCode);
        using var admin = Client(_admin, ("admin", "shared"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        var status = await ReadJson(await applicant.GetAsync("/api/role-applications/provider-status"));
        Assert.True(status.GetProperty("providerAccessEnabled").GetBoolean());
    }

    [Theory]
    [InlineData(null, 3, "Colombo", "Repairs")]
    [InlineData("electrical", null, "Colombo", "Repairs")]
    [InlineData("electrical", 3, " ", "Repairs")]
    [InlineData("electrical", 3, "Colombo", null)]
    public async Task IncompleteProviderDetailsAreRefusedInsteadOfCreatingACustomerWithoutAnApplication(
        string? specialization, int? experience, string? area, string? description)
    {
        using var client = _host.GetTestClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = "partial@workflow.test", password = "ValidPassword123!", displayName = "Partial", role = "normal_user",
            mobileNumber = "0771234567", acceptTerms = true, acceptPrivacy = true,
            providerSpecialization = specialization, providerExperienceYears = experience,
            providerServiceArea = area, providerDescription = description
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Service provider registration requires", await response.Content.ReadAsStringAsync());
        await using var db = Db();
        Assert.False(await db.Users.AnyAsync(x => x.NormalizedLoginIdentifier == "partial@workflow.test"));
        Assert.Empty(await db.RoleApplications.ToListAsync());
    }

    [Fact]
    public async Task CustomerRegistrationIsUnchangedAndCreatesNoApplication()
    {
        using var client = _host.GetTestClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = "customer@workflow.test", password = "ValidPassword123!", displayName = "Customer", role = "normal_user",
            mobileNumber = "0771234567", acceptTerms = true, acceptPrivacy = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal("normal_user", body.GetProperty("role").GetString());
        Assert.Equal("pending", body.GetProperty("accountStatus").GetString());
        await using var db = Db();
        Assert.Empty(await db.RoleApplications.ToListAsync());
    }

    private Task<HttpResponseMessage> Register(string email, string name, string specialization)
        => _host.GetTestClient().PostAsJsonAsync("/api/auth/register", new
        {
            // The body the Flutter CreateAccountScreen sends for a service provider.
            email, password = "ValidPassword123!", displayName = name, role = "normal_user",
            mobileNumber = "0771234567", acceptTerms = true, acceptPrivacy = true,
            providerSpecialization = specialization, providerExperienceYears = 3,
            providerServiceArea = "Colombo", providerDescription = "Wiring, switches and repairs"
        });

    private Task<HttpResponseMessage> VerifyOtp(string email)
        => _host.GetTestClient().PostAsJsonAsync("/api/auth/register/verify-otp", new { email, otp = _mail.CodeFor(email) });

    private async Task<Guid> UserId(string email)
    {
        await using var db = Db();
        return await db.Users.Where(x => x.NormalizedLoginIdentifier == email).Select(x => x.UserId).SingleAsync();
    }

    private async Task<Guid> ApplicationId(Guid userId)
    {
        await using var db = Db();
        return await db.RoleApplications.Where(x => x.UserId == userId).Select(x => x.ApplicationId).SingleAsync();
    }

    private async Task<Guid[]> Search(Guid categoryId)
    {
        var results = await ReadJson(await _host.GetTestClient().GetAsync($"/api/service-discovery/search?categoryId={categoryId}"));
        return results.EnumerateArray().Select(x => Guid.Parse(x.GetProperty("providerId").GetString()!)).ToArray();
    }

    private async Task SubmitNic(HttpClient applicant, Guid applicationId)
    {
        Assert.Equal(HttpStatusCode.OK, (await Upload(applicant, applicationId, "front", SyntheticPng(3))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(applicant, applicationId, "back", SyntheticPng(4))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await applicant.PostAsync($"/api/role-applications/{applicationId}/identity/submit", null)).StatusCode);
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, Guid id, string side, byte[] bytes)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(file, "file", "nic.png");
        return await client.PutAsync($"/api/role-applications/{id}/identity/{side}", content);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private HttpClient Client(Guid user, params (string Role, string Scope)[] roles)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.ToString(),
            ["role"] = roles.Select(x => x.Role).ToArray(),
            ["role_scopes"] = roles.Select(x => new Dictionary<string, string> { ["roleCode"] = x.Role, ["scope"] = x.Scope }).ToArray()
        };
        if (roles.Any(x => x.Role == "admin"))
        {
            var session = Guid.NewGuid();
            claims["sid"] = session.ToString("D");
            var now = DateTime.UtcNow;
            using var db = Db();
            db.AdminSessions.Add(new AdminSession { SessionId = session, UserId = user, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(1) });
            db.SaveChanges();
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = Issuer, Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1), NotBefore = DateTime.UtcNow.AddMinutes(-1), Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        var client = _host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private AranDbContext Db() => new(_options);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        return connection;
    }

    private static byte[] SyntheticPng(byte red)
    {
        using var image = new MemoryStream();
        image.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        static void Chunk(Stream target, string name, byte[] content)
        {
            Span<byte> size = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(size, (uint)content.Length);
            target.Write(size);
            var chunk = System.Text.Encoding.ASCII.GetBytes(name).Concat(content).ToArray();
            target.Write(chunk);
            uint crc = uint.MaxValue;
            foreach (var item in chunk) { crc ^= item; for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u); }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(size, ~crc);
            target.Write(size);
        }
        Chunk(image, "IHDR", new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0 });
        using var compressed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(new byte[] { 0, red, 1, 2, 255 });
        Chunk(image, "IDAT", compressed.ToArray());
        Chunk(image, "IEND", []);
        return image.ToArray();
    }

    public void Dispose()
    {
        _host.Dispose();
        _anchor.Dispose();
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _codes = new(StringComparer.OrdinalIgnoreCase);

        public string CodeFor(string email) => _codes[email];

        public Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        {
            var code = Regex.Match(messageBody, "\\b[0-9]{6}\\b");
            if (code.Success) _codes[recipientEmail] = code.Value;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryNicStorage : IPrivateNicStorage
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _files = new();
        public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct)
        {
            _files[key] = content.ToArray();
            return Task.CompletedTask;
        }
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(_files[key], writable: false));
        public Task DeleteAsync(string key, CancellationToken ct) { _files.TryRemove(key, out _); return Task.CompletedTask; }
    }
}
