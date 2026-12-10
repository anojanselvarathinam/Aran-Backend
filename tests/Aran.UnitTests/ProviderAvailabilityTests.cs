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

public sealed class ProviderAvailabilityTests : IDisposable
{
    private readonly string _connection = $"Data Source=availability-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=5";
    private readonly SqliteConnection _anchor;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly SyntheticProviderJobState _jobs = new();
    private readonly SyntheticReminderSender _sender = new();
    private readonly AdjustableClock _clock = new();
    private readonly IHost _host;
    private readonly Guid _admin = Guid.NewGuid(), _owner = Guid.NewGuid(), _other = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid(), _otherProvider = Guid.NewGuid();
    private readonly Guid _adminRole = Guid.NewGuid(), _providerRole = Guid.NewGuid();
    private const string Route = "/api/providers/me/availability";

    public ProviderAvailabilityTests()
    {
        _anchor = Open();
        using (var db = Db())
        {
            db.Database.EnsureCreated();
            db.Roles.AddRange(new Role { RoleId = _adminRole, RoleCode = "admin", Scope = "shared" },
                new Role { RoleId = _providerRole, RoleCode = "service_provider", Scope = "nearfix" });
            foreach (var id in new[] { _admin, _owner, _other })
                db.Users.Add(new User { UserId = id, LoginIdentifier = $"{id}@example.test",
                    NormalizedLoginIdentifier = $"{id}@example.test", AccountStatus = "active" });
            db.UserRoles.AddRange(new UserRole { UserId = _admin, RoleId = _adminRole },
                new UserRole { UserId = _owner, RoleId = _providerRole },
                new UserRole { UserId = _other, RoleId = _providerRole });
            db.Providers.AddRange(new Provider { ProviderId = _provider, UserId = _owner, DisplayName = "Owner",
                VerificationStatus = ProviderVerificationStatus.Verified, IsAvailable = false },
                new Provider { ProviderId = _otherProvider, UserId = _other, DisplayName = "Other",
                    VerificationStatus = ProviderVerificationStatus.Verified, IsAvailable = false });
            db.SaveChanges();
        }
        _host = new HostBuilder().UseEnvironment(Environments.Development).ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddScoped(_ => Open());
                services.AddDbContext<AranDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<SqliteConnection>())
                    .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
                services.AddProviderServices();
                services.AddSingleton<Aran.Api.Services.IEmailSender, SyntheticEmailSender>();
                services.AddSingleton<IProviderJobState>(_jobs);
                services.AddSingleton<IProviderReminderSender>(_sender);
                services.AddSingleton<TimeProvider>(_clock);
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true, IssuerSigningKey = _key, ValidateIssuer = true, ValidIssuer = "availability-tests",
                        ValidateAudience = true, ValidAudience = "availability-tests", ValidateLifetime = true,
                        RequireSignedTokens = true, RequireExpirationTime = true, ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                        ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                    };
                });
                services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
                services.AddAuthorization(options =>
                {
                    options.AddPolicy("SharedAdmin", p => p.RequireAuthenticatedUser()
                        .AddRequirements(new RoleScopeRequirement("admin", "shared")));
                    options.AddPolicy("NearFixServiceProvider", p => p.RequireAuthenticatedUser()
                        .AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));
                });
                services.AddControllers().AddApplicationPart(typeof(ProviderAvailabilityController).Assembly);
                services.AddOpenApi();
            }).Configure(app =>
            {
                app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
                app.UseEndpoints(e => { e.MapControllers(); e.MapOpenApi(); });
            })).Start();
    }

    [Fact]
    public async Task ScheduleRequiresProviderAndIsIsolatedWithVersionChecks()
    {
        const string path = "/api/providers/me/schedule";
        using var anonymous = Client(); using var owner = Client(_owner); using var other = Client(_other);
        using var admin = Client(_admin, true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.GetAsync(path)).StatusCode);
        var request = new SetProviderScheduleRequest(31, new TimeOnly(9, 0), new TimeOnly(17, 0),
            "Asia/Colombo", false, null, null, false, 0);
        var saved = await owner.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var result = (await saved.Content.ReadFromJsonAsync<ProviderSchedule>())!;
        Assert.Equal(_provider, result.ProviderId);
        Assert.Equal(1, result.Version);
        Assert.Equal(HttpStatusCode.NoContent, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(path, request with { Version = 1, EmergencyPause = true })).StatusCode);
        Assert.True((await owner.GetFromJsonAsync<ProviderSchedule>(path))!.EmergencyPause);
    }

    [Fact]
    public async Task UnknownJobStateFailsClosedAndBusyCannotBeOverridden()
    {
        using var owner = Client(_owner); using var publicClient = Client();
        _jobs.Default = ProviderJobState.Unavailable;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.GetAsync("/api/providers/me/active-job")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.PutAsJsonAsync(Route, new { status = "Available" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await publicClient.GetAsync($"/api/providers/{_provider}/availability")).StatusCode);
        _jobs.Set(_provider, new ProviderJobState(true, Guid.NewGuid()));
        Assert.Equal("Busy", (await owner.GetFromJsonAsync<AvailabilityResponse>(Route))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(Route, new { status = "Offline" })).StatusCode);
        Assert.NotNull((await owner.GetFromJsonAsync<ActiveProviderJobResponse>("/api/providers/me/active-job"))!.ActiveJobId);
        using var db = Db(); Assert.Null((await db.Providers.SingleAsync(x => x.ProviderId == _provider)).OfflineSinceUtc);
    }

    [Fact]
    public async Task AvailableOfflineTransitionsPreserveCycleAndRejectInvalidStatus()
    {
        using var owner = Client(_owner);
        Assert.Equal("Offline", (await owner.GetFromJsonAsync<AvailabilityResponse>(Route))!.Status);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(Route, new { status = "Available" })).StatusCode);
        Assert.Equal("Available", (await owner.GetFromJsonAsync<AvailabilityResponse>(Route))!.Status);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(Route, new { status = "Offline" })).StatusCode);
        using var db = Db();
        var first = await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == _provider);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, first.OfflineSinceUtc);
        Assert.NotNull(first.InactivityCycleId);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        var again = await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == _provider);
        Assert.Equal(first.InactivityCycleId, again.InactivityCycleId);
        foreach (var status in new[] { "Busy", "offline", "Unknown", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(Route, new { status })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(Route, new { })).StatusCode);
        await owner.PutAsJsonAsync(Route, new { status = "Available" });
        var reset = await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == _provider);
        Assert.Null(reset.OfflineSinceUtc); Assert.Null(reset.InactivityCycleId);
    }

    [Fact]
    public async Task PoliciesPersistedEligibilityAndOwnershipProtectAllWritePaths()
    {
        using var anonymous = Client(); using var owner = Client(_owner);
        using var admin = Client(_admin, true); using var other = Client(_other);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(Route, new { status = "Available" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync("/api/admin/providers/reactivation-requests")).StatusCode);
        await owner.PutAsJsonAsync(Route, new { status = "Offline", providerId = _otherProvider });
        Assert.Equal(_provider, (await owner.GetFromJsonAsync<AvailabilityResponse>(Route))!.ProviderId);
        using var db = Db();
        await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "suspended"));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(Route)).StatusCode);
        await db.Users.Where(x => x.UserId == _owner).ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, "active"));
        await db.UserRoles.Where(x => x.UserId == _owner).ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task ReminderStartsAfterFourteenDaysAndSubmissionStartsSevenDayDeadline()
    {
        using var owner = Client(_owner);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14) - TimeSpan.FromSeconds(1));
        await Process(); Assert.Empty((await Read()).Reminders);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Process(); await Process();
        Assert.Single((await Read()).Reminders); Assert.Single((await Read()).Attempts);
        Assert.Equal(1, _sender.Calls);
        Assert.Equal("Submitted", (await Read()).Reminders[0].Status);
        _clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        await Process(); Assert.True((await Read()).Provider.IsActive);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Process();
        var state = await Read();
        Assert.False(state.Provider.IsActive); Assert.Equal("Inactivity", state.Provider.DeactivationReason);
        Assert.Equal("active", (await Db().Users.SingleAsync(x => x.UserId == _owner)).AccountStatus);
    }

    [Fact]
    public async Task ConfirmationKeepsProviderOfflineAndStartsNewCycleWithoutDuplicateReminder()
    {
        using var owner = Client(_owner);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14)); await Process();
        var before = await Read();
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/providers/me/inactivity-confirmation", null)).StatusCode);
        var after = await Read();
        Assert.False(after.Provider.IsAvailable); Assert.True(after.Provider.IsActive);
        Assert.NotEqual(before.Provider.InactivityCycleId, after.Provider.InactivityCycleId);
        Assert.NotNull(after.Reminders[0].ConfirmedAtUtc);
        await owner.PostAsync("/api/providers/me/inactivity-confirmation", null);
        Assert.Equal(after.Provider.InactivityCycleId, (await Read()).Provider.InactivityCycleId);
        _clock.Advance(TimeSpan.FromDays(7)); await Process();
        Assert.True((await Read()).Provider.IsActive); Assert.Equal(1, _sender.Calls);
    }

    [Fact]
    public async Task KnownFailedAttemptsRetryWithBoundedBackoffButUnknownDeliveryNeverRetriesOrDeactivates()
    {
        using var owner = Client(_owner);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14));
        _sender.Result = ReminderSubmission.NotSubmitted;
        await Process(); Assert.Equal("Pending", (await Read()).Reminders[0].Status);
        await Process(); Assert.Equal(1, _sender.Calls);
        _clock.Advance(TimeSpan.FromHours(1));
        _sender.Result = ReminderSubmission.Uncertain;
        await Process();
        Assert.Equal(2, _sender.Calls);
        Assert.Equal("Uncertain", (await Read()).Reminders[0].Status);
        _clock.Advance(TimeSpan.FromDays(21)); await Process();
        Assert.True((await Read()).Provider.IsActive); Assert.Equal(2, _sender.Calls);
    }

    [Fact]
    public async Task ActiveOrUnknownWorkPreventsReminderAndDeactivation()
    {
        using var owner = Client(_owner);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14));
        _jobs.Set(_provider, ProviderJobState.Unavailable);
        await Process(); Assert.Empty((await Read()).Reminders);
        _jobs.Set(_provider, new ProviderJobState(true, Guid.NewGuid()));
        await Process(); Assert.Empty((await Read()).Reminders);
        _jobs.Set(_provider, ProviderJobState.None);
        await Process();
        _clock.Advance(TimeSpan.FromDays(7));
        _jobs.Set(_provider, ProviderJobState.Unavailable);
        await Process(); Assert.True((await Read()).Provider.IsActive);
        _jobs.Set(_provider, new ProviderJobState(true, Guid.NewGuid()));
        await Process(); Assert.True((await Read()).Provider.IsActive);
    }

    [Fact]
    public async Task DurableClaimPreventsConcurrentDuplicateReminderSubmission()
    {
        using var owner = Client(_owner);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14));
        _sender.Pause = true;
        var first = Process();
        await _sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Process();
        Assert.Equal(1, _sender.Calls);
        Assert.Equal("Sending", Assert.Single((await Read()).Reminders).Status);
        _sender.Release.SetResult();
        await first;
        Assert.Equal("Submitted", Assert.Single((await Read()).Reminders).Status);
        Assert.Single((await Read()).Attempts);
    }

    [Fact]
    public async Task ReactivationRequiresInactivityReasonAndAdminApprovalAndReturnsOffline()
    {
        using var owner = Client(_owner);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/providers/me/reactivation-request", null)).StatusCode);
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14)); await Process();
        _clock.Advance(TimeSpan.FromDays(7)); await Process();
        using var admin = Client(_admin, true);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(Route)).StatusCode);
        var first = await owner.PostAsync("/api/providers/me/reactivation-request", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var request = (await first.Content.ReadFromJsonAsync<ProviderReactivationRequest>())!;
        Assert.Equal(request.RequestId, (await (await owner.PostAsync("/api/providers/me/reactivation-request", null))
            .Content.ReadFromJsonAsync<ProviderReactivationRequest>())!.RequestId);
        Assert.Single((await admin.GetFromJsonAsync<ProviderReactivationRequest[]>("/api/admin/providers/reactivation-requests"))!);
        _jobs.Set(_provider, ProviderJobState.Unavailable);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.PatchAsJsonAsync($"/api/admin/providers/reactivation-requests/{request.RequestId}/approve", new { notes = "Okay" })).StatusCode);
        _jobs.Set(_provider, ProviderJobState.None);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/admin/providers/reactivation-requests/{request.RequestId}/approve", new { notes = "Okay" })).StatusCode);
        var state = await Read(); Assert.True(state.Provider.IsActive); Assert.False(state.Provider.IsAvailable);
        Assert.Null(state.Provider.DeactivationReason); Assert.Equal("Approved", (await Db().ProviderReactivationRequests.SingleAsync()).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"/api/admin/providers/reactivation-requests/{request.RequestId}/approve", new { notes = "Again" })).StatusCode);
    }

    [Fact]
    public async Task AdministrativeDeactivationCannotUseInactivityReactivationAndRejectPreservesHistory()
    {
        using var owner = Client(_owner);
        using (var db = Db())
        {
            await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsActive, false).SetProperty(x => x.DeactivationReason, "Administrative"));
        }
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/providers/me/reactivation-request", null)).StatusCode);
        using (var db = Db())
        {
            await db.Providers.Where(x => x.ProviderId == _provider).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsActive, true).SetProperty(x => x.DeactivationReason, (string?)null));
        }
        await owner.PutAsJsonAsync(Route, new { status = "Offline" });
        _clock.Advance(TimeSpan.FromDays(14)); await Process();
        _clock.Advance(TimeSpan.FromDays(7)); await Process();
        using var admin = Client(_admin, true);
        var item = (await (await owner.PostAsync("/api/providers/me/reactivation-request", null))
            .Content.ReadFromJsonAsync<ProviderReactivationRequest>())!;
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(
            $"/api/admin/providers/reactivation-requests/{item.RequestId}/reject", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(
            $"/api/admin/providers/reactivation-requests/{item.RequestId}/reject", new { notes = "Needs review" })).StatusCode);
        var state = await Read(); Assert.False(state.Provider.IsActive);
        var reviewed = Assert.Single((await Db().ProviderReactivationRequests.AsNoTracking().ToArrayAsync()));
        Assert.Equal("Rejected", reviewed.Status); Assert.Equal(_admin, reviewed.ReviewedBy);
        Assert.NotNull(reviewed.ReviewedAtUtc);
    }

    [Fact]
    public async Task OpenApiRegistersSixProviderEndpointsAndThreeAdminReviewEndpoints()
    {
        using var client = Client();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var (path, method) in new[] { (Route, "get"), (Route, "put"),
            ("/api/providers/{id}/availability", "get"), ("/api/providers/me/active-job", "get"),
            ("/api/providers/me/inactivity-confirmation", "post"), ("/api/providers/me/reactivation-request", "post"),
            ("/api/admin/providers/reactivation-requests", "get"),
            ("/api/admin/providers/reactivation-requests/{id}/approve", "patch"),
            ("/api/admin/providers/reactivation-requests/{id}/reject", "patch") })
            Assert.True(paths.GetProperty(path).TryGetProperty(method, out _));
    }

    private async Task Process()
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ProviderInactivityProcessor>().ProcessAsync(_provider);
    }
    private async Task<(Provider Provider, ProviderInactivityReminder[] Reminders, ProviderReminderAttempt[] Attempts)> Read()
    {
        using var db = Db();
        return (await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == _provider),
            await db.ProviderInactivityReminders.AsNoTracking().ToArrayAsync(),
            await db.ProviderReminderAttempts.AsNoTracking().ToArrayAsync());
    }
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection); connection.Open();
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
            var sid = Guid.NewGuid(); var now = _clock.GetUtcNow().UtcDateTime; claims["sid"] = sid.ToString("D");
            using var db = Db();
            db.AdminSessions.Add(new AdminSession { SessionId = sid, UserId = user.Value, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) }); db.SaveChanges();
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "availability-tests", Audience = "availability-tests", Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
    public void Dispose() { _host.Dispose(); _anchor.Dispose(); }

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }
    private sealed class SyntheticReminderSender : IProviderReminderSender
    {
        public int Calls { get; private set; }
        public ReminderSubmission Result { get; set; } = ReminderSubmission.Submitted;
        public bool Pause { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ReminderSubmission> SubmitAsync(string recipient, CancellationToken ct)
        {
            Calls++;
            Entered.TrySetResult();
            if (Pause) await Release.Task.WaitAsync(ct);
            return Result;
        }
    }
}
