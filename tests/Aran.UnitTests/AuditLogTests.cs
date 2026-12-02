using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class AuditLogTests : IDisposable
{
    private const string Route = "/api/admin/audit-logs";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new();
    private readonly Guid _adminUserId = Guid.NewGuid();
    private readonly Guid _adminRoleId = Guid.NewGuid();
    private Guid _lastSessionId;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public AuditLogTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
            db.Roles.Add(new Role { RoleId = _adminRoleId, RoleCode = "admin", Scope = "shared" });
            db.Users.Add(new User { UserId = _adminUserId, LoginIdentifier = "admin@example.test",
                NormalizedLoginIdentifier = "admin@example.test", AccountStatus = "active" });
            db.UserRoles.Add(new UserRole { UserId = _adminUserId, RoleId = _adminRoleId });
            db.SaveChanges();
        }
        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands));
            services.AddSingleton<TimeProvider>(_clock);
            services.AddAuditLogServices();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                    ValidateIssuer = true, ValidIssuer = "audit-tests",
                    ValidateAudience = true, ValidAudience = "audit-tests",
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero,
                    RoleClaimType = "role"
                };
            });
            services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
            services.AddAuthorization(options => options.AddPolicy("SharedAdmin", policy =>
                policy.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared"))));
            services.AddControllers().AddApplicationPart(typeof(AuditLogsController).Assembly);
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).Start();
        _client = _host.GetTestClient();
    }

    [Fact]
    public async Task CallerPersistsSafeChangesAndServerUtcTimestamp()
    {
        var actor = Guid.NewGuid();
        var entity = Guid.NewGuid();
        var id = await Record(new(actor, AuditModule.NearFix, AuditAction.StatusChanged,
            AuditEntityType.Provider, entity, Json("{\"isActive\":false}"), Json("{\"isActive\":true}")));
        using var db = new AranDbContext(_options);
        var stored = await db.AuditLogs.SingleAsync();
        Assert.Equal(id, stored.AuditId);
        Assert.Equal(actor, stored.ActorUserId);
        Assert.Equal(entity, stored.EntityId);
        Assert.Equal(_clock.Utc.UtcDateTime, stored.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, stored.CreatedAt.Kind);
        Assert.Contains("isActive", stored.NewValues);
        Authorize();
        var result = await _client.GetFromJsonAsync<AuditLogResponse>($"{Route}/{id}");
        Assert.Equal(id, result!.AuditId);
        Assert.True(result.NewValues!.Value.GetProperty("isActive").GetBoolean());
        Assert.False(result.OldValues!.Value.GetProperty("isActive").GetBoolean());
        Assert.Equal(DateTimeKind.Utc, result.CreatedAt.Kind);
    }

    [Fact]
    public async Task SystemEventsMayOmitActorEntityAndChanges()
    {
        var id = await Record(new(null, AuditModule.Shared, AuditAction.Updated, AuditEntityType.Role, null));
        using var db = new AranDbContext(_options);
        var entry = await db.AuditLogs.SingleAsync(x => x.AuditId == id);
        Assert.Null(entry.ActorUserId);
        Assert.Null(entry.EntityId);
        Assert.Null(entry.OldValues);
        Assert.Null(entry.NewValues);
    }

    [Fact]
    public async Task HistoryCombinesAllFiltersAndNormalizesOffsetDates()
    {
        var actor = Guid.NewGuid();
        var entity = Guid.NewGuid();
        var request = new AuditLogWriteRequest(actor, AuditModule.NearFix, AuditAction.Updated, AuditEntityType.Provider, entity);
        var expected = await Record(request);
        await Record(request with { ActorUserId = Guid.NewGuid() });
        await Record(request with { Module = AuditModule.Shared });
        await Record(request with { Action = AuditAction.Created });
        await Record(request with { EntityType = AuditEntityType.Role });
        await Record(request with { EntityId = Guid.NewGuid() });
        _clock.Utc = _clock.Utc.AddDays(-1);
        await Record(request);
        _clock.Utc = _clock.Utc.AddDays(2);
        await Record(request);
        Authorize();
        var response = await _client.GetFromJsonAsync<AuditLogPage>(Route +
            $"?actorUserId={actor}&entityId={entity}&module=NearFix&action=Updated&entityType=Provider" +
            "&from=2026-01-01T05:30:00%2B05:30&to=2026-01-01T05:30:00%2B05:30");
        Assert.Equal(1, response!.TotalCount);
        Assert.Equal(expected, Assert.Single(response.Items).AuditId);
    }

    [Fact]
    public async Task PaginationIsBoundedAndStableForEqualTimestamps()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(await Record(Event()));
        Authorize();
        var first = await _client.GetFromJsonAsync<AuditLogPage>(Route + "?page=1&pageSize=2");
        var second = await _client.GetFromJsonAsync<AuditLogPage>(Route + "?page=2&pageSize=2");
        var repeat = await _client.GetFromJsonAsync<AuditLogPage>(Route + "?page=1&pageSize=2");
        var expected = ids.OrderByDescending(id => id.ToString(), StringComparer.Ordinal).ToArray();
        Assert.Equal(5, first!.TotalCount);
        Assert.Equal(expected.Take(2), first.Items.Select(x => x.AuditId));
        Assert.Equal(expected.Skip(2).Take(2), second!.Items.Select(x => x.AuditId));
        Assert.Equal(first.Items.Select(x => x.AuditId), repeat!.Items.Select(x => x.AuditId));
        var empty = await _client.GetFromJsonAsync<AuditLogPage>(Route + "?page=4&pageSize=2");
        Assert.Empty(empty!.Items);
        Assert.Equal(5, empty.TotalCount);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=1000001")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("module=unknown")]
    [InlineData("module=999")]
    [InlineData("action=999")]
    [InlineData("entityType=999")]
    [InlineData("actorUserId=00000000-0000-0000-0000-000000000000")]
    [InlineData("entityId=invalid")]
    [InlineData("entityId=00000000-0000-0000-0000-000000000000")]
    [InlineData("from=invalid")]
    [InlineData("from=2026-02-01T00:00:00Z&to=2026-01-01T00:00:00Z")]
    public async Task InvalidFiltersReturn400(string query)
    {
        Authorize();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(Route + "?" + query)).StatusCode);
    }

    [Theory]
    [InlineData("not-a-guid", HttpStatusCode.BadRequest)]
    [InlineData("00000000-0000-0000-0000-000000000000", HttpStatusCode.BadRequest)]
    [InlineData("00000000-0000-0000-0000-000000000001", HttpStatusCode.NotFound)]
    public async Task InvalidAndMissingIdsHaveAppropriateStatus(string id, HttpStatusCode status)
    {
        Authorize();
        Assert.Equal(status, (await _client.GetAsync($"{Route}/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/00000000-0000-0000-0000-000000000001")]
    public async Task BothEndpointsRequireTrustedAdministrator(string suffix)
    {
        _client.DefaultRequestHeaders.Add("X-Role", "admin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(Route + suffix)).StatusCode);
        Authorize("normal_user", "shared");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route + suffix)).StatusCode);
        Authorize("admin", "nearfix");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route + suffix)).StatusCode);
        Authorize("admin", "shared", wrongKey: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(Route + suffix)).StatusCode);
        Authorize("admin", "shared", expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(Route + suffix)).StatusCode);
    }

    [Fact]
    public async Task PersistedAdminRoleRevocationRejectsAnAlreadyIssuedJwt()
    {
        Authorize();
        using (var db = new AranDbContext(_options))
        {
            var assignment = await db.UserRoles.SingleAsync(x => x.UserId == _adminUserId);
            db.UserRoles.Remove(assignment);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task MissingOrRevokedAdminSessionRejectsAnOtherwiseValidJwt()
    {
        Authorize(includeSession: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route)).StatusCode);
        Authorize(includeSession: false, sessionClaim: "not-a-guid");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route)).StatusCode);
        Authorize();
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(Route)).StatusCode);
        using (var db = new AranDbContext(_options))
        {
            var session = await db.AdminSessions.SingleAsync(x => x.SessionId == _lastSessionId);
            session.RevokedAtUtc = _clock.GetUtcNow().UtcDateTime;
            session.RevocationReason = "logout";
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task ExpiredPersistedSessionRejectsAnOtherwiseValidJwt()
    {
        Authorize();
        using (var db = new AranDbContext(_options))
        {
            var session = await db.AdminSessions.SingleAsync(x => x.SessionId == _lastSessionId);
            session.CreatedAtUtc = _clock.GetUtcNow().UtcDateTime.AddHours(-24).AddSeconds(-2);
            session.AbsoluteExpiresAtUtc = _clock.GetUtcNow().UtcDateTime.AddSeconds(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Route)).StatusCode);
    }

    [Theory]
    [InlineData("POST", "")]
    [InlineData("PUT", "/00000000-0000-0000-0000-000000000001")]
    [InlineData("PATCH", "/00000000-0000-0000-0000-000000000001")]
    [InlineData("DELETE", "/00000000-0000-0000-0000-000000000001")]
    public async Task NoPublicWriteEndpointsExist(string method, string suffix)
    {
        Authorize();
        using var request = new HttpRequestMessage(new HttpMethod(method), Route + suffix);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("{\"password\":\"private-value\"}")]
    [InlineData("{\"passwordHash\":\"private-value\"}")]
    [InlineData("{\"accessToken\":\"private-value\"}")]
    [InlineData("{\"refreshToken\":\"private-value\"}")]
    [InlineData("{\"credentials\":{\"secret\":\"private-value\"}}")]
    [InlineData("{\"email\":\"private-value\"}")]
    [InlineData("{\"displayName\":\"private-value\"}")]
    [InlineData("{\"status\":\"private-value\"}")]
    [InlineData("{\"isActive\":{\"token\":\"private-value\"}}")]
    [InlineData("{\"isActive\":[\"private-value\"]}")]
    [InlineData("{\"isActive\":true,\"isActive\":false}")]
    [InlineData("{\"experienceYears\":\"private-value\"}")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task SensitiveOrUnapprovedPayloadsAreRejectedBeforePersistence(string json)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { NewValues = Json(json) }));
        Assert.DoesNotContain("private-value", error.Message);
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { OldValues = Json(json) }));
        using var db = new AranDbContext(_options);
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [Fact]
    public async Task ReadResponsesSuppressUnsafeDirectSqlPayloadsAndDisableCaching()
    {
        var id = await Record(Event());
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE audit_logs SET new_values = {"{\"password\":\"private-value\"}"} WHERE audit_id = {id}");
        Authorize();
        foreach (var route in new[] { Route, $"{Route}/{id}" })
        {
            var response = await _client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("private-value", await response.Content.ReadAsStringAsync());
            Assert.True(response.Headers.CacheControl!.NoStore);
        }
    }

    [Fact]
    public async Task InternalServiceAlsoValidatesIdentifiersEnumsPagingAndPayloadSize()
    {
        using var scope = _host.Services.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IAuditLogReader>();
        await Assert.ThrowsAsync<ValidationException>(() => reader.GetAsync(new AuditLogQuery { PageSize = 101 }));
        await Assert.ThrowsAsync<ValidationException>(() => reader.GetByIdAsync(Guid.Empty));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { ActorUserId = Guid.Empty }));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { EntityId = Guid.Empty }));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { Module = (AuditModule)999 }));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { Action = (AuditAction)999 }));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { EntityType = (AuditEntityType)999 }));
        await Assert.ThrowsAsync<ValidationException>(() => Record(Event() with { NewValues = Json("{\"status\":\"" + new string('x', 4096) + "\"}") }));
    }

    [Fact]
    public async Task ExistingAuditPropertiesCannotBeUpdatedThroughEf()
    {
        var id = await Record(Event());
        using var db = new AranDbContext(_options);
        var entry = await db.AuditLogs.SingleAsync(x => x.AuditId == id);
        db.Entry(entry).Property(x => x.Action).CurrentValue = AuditAction.Deleted;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task DatabaseFailuresReturnSafe503()
    {
        using (var db = new AranDbContext(_options)) await db.Database.ExecuteSqlRawAsync("DROP TABLE audit_logs");
        Authorize();
        foreach (var route in new[] { Route, $"{Route}/{Guid.NewGuid()}" })
        {
            var response = await _client.GetAsync(route);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("SQLite", body);
            Assert.DoesNotContain("no such table", body);
        }
    }

    [Fact]
    public async Task ProductionTokenServiceAdministratorCanReadBothEndpoints()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "audit-tests", ["Jwt:Audience"] = "audit-tests",
            ["Jwt:SigningKey"] = Convert.ToBase64String(_key.Key)
        }).Build();
        var token = new JwtTokenService(config).GenerateAccessToken(_adminUserId, [new LoginRole("admin", "shared")]);
        using (var db = new AranDbContext(_options))
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            db.AdminSessions.Add(new AdminSession { SessionId = token.AdminSessionId!.Value, UserId = _adminUserId,
                CreatedAtUtc = now, LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) });
            db.SaveChanges();
        }
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        var id = await Record(Event());
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"{Route}/{id}")).StatusCode);
    }

    [Fact]
    public async Task NewestEventsComeFirstAndActorDeletionPreservesHistory()
    {
        var actor = Guid.NewGuid();
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO users (user_id, login_identifier, normalized_login_identifier) VALUES ({actor}, {"audit-test-user"}, {"audit-test-user"})");
        var oldId = await Record(Event() with { ActorUserId = actor });
        _clock.Utc = _clock.Utc.AddMinutes(1);
        var newId = await Record(Event() with { ActorUserId = actor });
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE user_id = {actor}");
        Authorize();
        var page = await _client.GetFromJsonAsync<AuditLogPage>(Route);
        Assert.Equal(new[] { newId, oldId }, page!.Items.Select(x => x.AuditId));
        Assert.All(page.Items, item => Assert.Equal(actor, item.ActorUserId));
    }

    [Fact]
    public async Task CancelledStagingDoesNotPersistOrLeaveAnAuditEntryPending()
    {
        using var scope = _host.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<IAuditLogWriter>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => writer.Stage(Event(), cancellation.Token));
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        Assert.Empty(db.ChangeTracker.Entries<AuditLog>());
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [Fact]
    public async Task StagingDoesNotPersistAuditOrUnrelatedTrackedChanges()
    {
        Guid auditId;
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            var existing = new ServiceCategory { Name = "Original category" };
            db.ServiceCategories.Add(existing);
            await db.SaveChangesAsync();
            existing.Name = "Uncommitted edit";
            db.ServiceCategories.Add(new ServiceCategory { Name = "Uncommitted addition" });

            auditId = scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(Event());
            var pending = Assert.Single(db.ChangeTracker.Entries<AuditLog>());
            Assert.Equal(auditId, pending.Entity.AuditId);
            Assert.Equal(EntityState.Added, pending.State);
            using var observer = new AranDbContext(_options);
            Assert.Empty(await observer.AuditLogs.ToListAsync());
            Assert.Equal("Original category", (await observer.ServiceCategories.SingleAsync()).Name);
        }
        // Disposing an unsaved caller scope must discard the staged audit record as well.
        using var afterDisposal = new AranDbContext(_options);
        Assert.False(await afterDisposal.AuditLogs.AnyAsync(x => x.AuditId == auditId));
        Assert.Equal("Original category", (await afterDisposal.ServiceCategories.SingleAsync()).Name);
    }

    [Fact]
    public async Task CallerCanCommitBusinessChangesAndAuditInOneTransaction()
    {
        Guid auditId;
        var category = new ServiceCategory { Name = "Committed category" };
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.ServiceCategories.Add(category);
            auditId = scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(Event() with
            {
                Module = AuditModule.NearFix, EntityType = AuditEntityType.ServiceCategory,
                EntityId = category.CategoryId, Action = AuditAction.Created
            });
            Assert.Equal(2, await db.SaveChangesAsync());
            await transaction.CommitAsync();
        }
        using var observer = new AranDbContext(_options);
        Assert.Equal(category.CategoryId, (await observer.ServiceCategories.SingleAsync()).CategoryId);
        var audit = await observer.AuditLogs.SingleAsync();
        Assert.Equal(auditId, audit.AuditId);
        Assert.Equal(category.CategoryId, audit.EntityId);
    }

    [Fact]
    public async Task CallerRollbackRemovesBusinessAndAuditWritesAcrossMultipleSaves()
    {
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.ServiceCategories.Add(new ServiceCategory { Name = "Rolled back category" });
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(Event());
            await db.SaveChangesAsync();
            Assert.Single(await db.AuditLogs.ToListAsync());
            await transaction.RollbackAsync();
        }
        using var observer = new AranDbContext(_options);
        Assert.Empty(await observer.AuditLogs.ToListAsync());
        Assert.Empty(await observer.ServiceCategories.ToListAsync());
    }

    [Fact]
    public async Task FailedCallerSaveDoesNotPersistEitherBusinessOrAuditChanges()
    {
        using (var db = new AranDbContext(_options))
        {
            db.ServiceCategories.Add(new ServiceCategory { Name = "Existing category" });
            await db.SaveChangesAsync();
        }
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.ServiceCategories.Add(new ServiceCategory { Name = "Existing category" });
            scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(Event());
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        using var observer = new AranDbContext(_options);
        Assert.Empty(await observer.AuditLogs.ToListAsync());
        Assert.Single(await observer.ServiceCategories.ToListAsync());
    }

    [Theory]
    [InlineData("sync", false)]
    [InlineData("sync-explicit", false)]
    [InlineData("async", false)]
    [InlineData("async-explicit", false)]
    [InlineData("sync", true)]
    [InlineData("sync-explicit", true)]
    [InlineData("async", true)]
    [InlineData("async-explicit", true)]
    public async Task AllSavePathsRejectAuditModificationAndDeletionBeforeWriting(string savePath, bool delete)
    {
        var id = await Record(Event());
        using (var db = new AranDbContext(_options))
        {
            var audit = await db.AuditLogs.SingleAsync(x => x.AuditId == id);
            db.ServiceCategories.Add(new ServiceCategory { Name = "Must not be saved" });
            if (delete) db.AuditLogs.Remove(audit);
            else db.Entry(audit).Property(x => x.Action).CurrentValue = AuditAction.Deleted;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveUsing(db, savePath));
            Assert.Equal("Existing audit records cannot be modified or deleted.", error.Message);
        }
        using var observer = new AranDbContext(_options);
        Assert.Equal(AuditAction.Updated, (await observer.AuditLogs.SingleAsync(x => x.AuditId == id)).Action);
        Assert.Empty(await observer.ServiceCategories.ToListAsync());
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("sync-explicit")]
    [InlineData("async")]
    [InlineData("async-explicit")]
    public async Task AuditGuardDetectsChangesWhenAutomaticDetectionIsDisabled(string savePath)
    {
        var id = await Record(Event());
        using var db = new AranDbContext(_options);
        var audit = await db.AuditLogs.SingleAsync(x => x.AuditId == id);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        // Simulate a property mutation without manually marking the entry Modified.
        typeof(AuditLog).GetProperty(nameof(AuditLog.Action))!.SetValue(audit, AuditAction.Deleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveUsing(db, savePath));
        using var observer = new AranDbContext(_options);
        Assert.Equal(AuditAction.Updated, (await observer.AuditLogs.SingleAsync()).Action);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("sync-explicit")]
    [InlineData("async")]
    [InlineData("async-explicit")]
    public async Task AllSavePathsAllowAuditInsertionAndOtherEntityUpdatesAndDeletes(string savePath)
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var category = new ServiceCategory { Name = "Editable category" };
        db.ServiceCategories.Add(category);
        var id = scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(Event());
        Assert.Equal(2, await SaveUsing(db, savePath));
        db.ChangeTracker.AcceptAllChanges();
        category.Name = "Updated category";
        Assert.Equal(1, await SaveUsing(db, savePath));
        db.ChangeTracker.AcceptAllChanges();
        using (var observer = new AranDbContext(_options))
            Assert.Equal("Updated category", (await observer.ServiceCategories.SingleAsync()).Name);
        db.ServiceCategories.Remove(category);
        Assert.Equal(1, await SaveUsing(db, savePath));
        using var finalObserver = new AranDbContext(_options);
        Assert.Empty(await finalObserver.ServiceCategories.ToListAsync());
        Assert.Equal(id, (await finalObserver.AuditLogs.SingleAsync()).AuditId);
    }

    private static Task<int> SaveUsing(AranDbContext db, string savePath) => savePath switch
    {
        "sync" => Task.FromResult(db.SaveChanges()),
        "sync-explicit" => Task.FromResult(db.SaveChanges(acceptAllChangesOnSuccess: false)),
        "async" => db.SaveChangesAsync(),
        "async-explicit" => db.SaveChangesAsync(acceptAllChangesOnSuccess: false),
        _ => throw new ArgumentOutOfRangeException(nameof(savePath))
    };

    [Fact]
    public void PostgreSqlMappingPreservesHistoryAndJsonbWithCommonBackendMigration()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseNpgsql().Options);
        var model = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AuditLog))!;
        Assert.Equal("public", model.GetSchema());
        Assert.Equal("audit_logs", model.GetTableName());
        Assert.Equal(9, model.GetProperties().Count());
        Assert.Equal("jsonb", model.FindProperty(nameof(AuditLog.OldValues))!.GetColumnType());
        Assert.Equal("jsonb", model.FindProperty(nameof(AuditLog.NewValues))!.GetColumnType());
        Assert.Equal("timestamp with time zone", model.FindProperty(nameof(AuditLog.CreatedAt))!.GetColumnType());
        Assert.Empty(model.GetForeignKeys());
        Assert.Equal(4, model.GetIndexes().Count());
        Assert.Equal(3, model.GetCheckConstraints().Count());
        Assert.All(model.GetProperties(), property => Assert.Equal(PropertySaveBehavior.Throw, property.GetAfterSaveBehavior()));
        // Common Backend follows the unchanged Authentication migration chain.
        Assert.Equal(new[]
        {
            "20261121214713_InitialNearFixServiceCategories", "20261123041237_AddNearFixProviders",
            "20261126091113_AddAuthenticationBaseline", "20261126093325_AddUserRolesRoleIdIndex",
            "20261126095357_AddEmailOtpChallenges", "20261126163906_SecureEmailOtpChallenges",
            "20261127233441_AddCommonBackendWithSecurity"
        }, db.Database.GetMigrations().Take(7));
    }

    private async Task<Guid> Record(AuditLogWriteRequest request)
    {
        using var scope = _host.Services.CreateScope();
        var id = scope.ServiceProvider.GetRequiredService<IAuditLogWriter>().Stage(request);
        await scope.ServiceProvider.GetRequiredService<AranDbContext>().SaveChangesAsync();
        return id;
    }

    private static AuditLogWriteRequest Event() => new(Guid.NewGuid(), AuditModule.Shared,
        AuditAction.Updated, AuditEntityType.User, Guid.NewGuid());
    private static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);

    private void Authorize(string role = "admin", string scope = "shared", bool wrongKey = false, bool expired = false,
        bool includeSession = true, string? sessionClaim = null)
    {
        var key = wrongKey ? new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) : _key;
        var principalUserId = role == "admin" && scope == "shared" ? _adminUserId : Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        if (role == "admin" && scope == "shared" && includeSession)
        {
            using var db = new AranDbContext(_options);
            var now = _clock.GetUtcNow().UtcDateTime;
            db.AdminSessions.Add(new AdminSession { SessionId = sessionId, UserId = _adminUserId,
                CreatedAtUtc = now, LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(24) });
            db.SaveChanges();
            _lastSessionId = sessionId;
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "audit-tests", Audience = "audit-tests",
            NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = DateTime.UtcNow.AddMinutes(expired ? -1 : 10),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = principalUserId.ToString(), ["role"] = new[] { role },
                ["role_scopes"] = new[] { new Dictionary<string, string> { ["roleCode"] = role, ["scope"] = scope } }
            }
        });
        if (role == "admin" && scope == "shared" && (includeSession || sessionClaim is not null))
            token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "audit-tests", Audience = "audit-tests", NotBefore = DateTime.UtcNow.AddMinutes(-10),
                Expires = DateTime.UtcNow.AddMinutes(expired ? -1 : 10), SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object> { ["sub"] = principalUserId.ToString(), ["role"] = new[] { role },
                    ["role_scopes"] = new[] { new Dictionary<string, string> { ["roleCode"] = role, ["scope"] = scope } },
                    ["sid"] = sessionClaim ?? sessionId.ToString("D") }
            });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _connection.Dispose();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}
