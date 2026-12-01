using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class NotificationTests : IDisposable
{
    private const string Route = "/api/notifications";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new();
    private readonly Guid _owner = Guid.NewGuid(), _other = Guid.NewGuid();
    private readonly IHost _host;
    private readonly HttpClient _client;

    public NotificationTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
            foreach (var id in new[] { _owner, _other })
                db.Users.Add(new User { UserId = id, LoginIdentifier = id.ToString(),
                    NormalizedLoginIdentifier = id.ToString(), AccountStatus = "active" });
            db.SaveChanges();
        }
        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands));
            services.AddSingleton<TimeProvider>(_clock);
            services.AddNotificationServices();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                    ValidateIssuer = true, ValidIssuer = "notification-tests",
                    ValidateAudience = true, ValidAudience = "notification-tests",
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero
                };
            });
            services.AddAuthorization();
            services.AddControllers().AddApplicationPart(typeof(NotificationsController).Assembly);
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
    [InlineData(NotificationType.AccountUpdated, NotificationModule.Shared)]
    [InlineData(NotificationType.ServiceUpdated, NotificationModule.NearFix)]
    [InlineData(NotificationType.RequestUpdated, NotificationModule.RescueLink)]
    public async Task WriterStagesSafeContentWithoutCommittingOtherChanges(NotificationType type, NotificationModule module)
    {
        using var db = new AranDbContext(_options);
        db.ServiceCategories.Add(new ServiceCategory { Name = "Pending business operation" });
        var reference = Guid.NewGuid();
        var id = Service(db).Stage(new(_owner, type, reference));
        using (var observer = new AranDbContext(_options))
        {
            Assert.Empty(await observer.Notifications.ToListAsync());
            Assert.Empty(await observer.ServiceCategories.ToListAsync());
        }
        await db.SaveChangesAsync();
        using var saved = new AranDbContext(_options);
        var item = await saved.Notifications.SingleAsync();
        Assert.Equal(id, item.NotificationId);
        Assert.Equal(reference, item.ReferenceId);
        Assert.Equal(module, item.Module);
        Assert.False(item.IsRead);
        Assert.Null(item.ReadAt);
        Assert.Equal(_clock.Utc.UtcDateTime, item.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, item.CreatedAt.Kind);
        Assert.Single(await saved.ServiceCategories.ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerTransactionCommitsOrRollsBackBusinessAndNotificationTogether(bool commit)
    {
        using (var db = new AranDbContext(_options))
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.ServiceCategories.Add(new ServiceCategory { Name = "Atomic business operation" });
            Service(db).Stage(new(_owner, NotificationType.ServiceUpdated));
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.Notifications.CountAsync());
            if (commit) await transaction.CommitAsync();
            else await transaction.RollbackAsync();
        }
        using var observer = new AranDbContext(_options);
        Assert.Equal(commit ? 1 : 0, await observer.Notifications.CountAsync());
        Assert.Equal(commit ? 1 : 0, await observer.ServiceCategories.CountAsync());
    }

    [Fact]
    public async Task FailedBusinessSaveDoesNotLeaveNotification()
    {
        using var db = new AranDbContext(_options);
        db.ServiceCategories.Add(new ServiceCategory { Name = "Duplicate" });
        await db.SaveChangesAsync();
        db.ServiceCategories.Add(new ServiceCategory { Name = "Duplicate" });
        Service(db).Stage(new(_owner, NotificationType.ServiceUpdated));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        using var observer = new AranDbContext(_options);
        Assert.Empty(await observer.Notifications.ToListAsync());
    }

    [Fact]
    public void InvalidOrCancelledEventsAreNotStaged()
    {
        using var db = new AranDbContext(_options);
        var service = Service(db);
        Assert.Throws<ValidationException>(() => service.Stage(new(Guid.Empty, NotificationType.AccountUpdated)));
        Assert.Throws<ValidationException>(() => service.Stage(new(_owner, (NotificationType)999)));
        Assert.Throws<ValidationException>(() => service.Stage(new(_owner, NotificationType.AccountUpdated, Guid.Empty)));
        Assert.Throws<ArgumentNullException>(() => service.Stage(null!));
        Assert.Throws<OperationCanceledException>(() => service.Stage(new(_owner, NotificationType.AccountUpdated), new CancellationToken(true)));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task RecipientForeignKeyIsEnforcedAtCommit()
    {
        using var db = new AranDbContext(_options);
        Service(db).Stage(new(Guid.NewGuid(), NotificationType.AccountUpdated));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("normal_user")]
    [InlineData("admin")]
    public async Task HistoryAndCountsAreOwnerScopedEvenWithSpoofedRecipient(string role)
    {
        var id = await Seed(_owner);
        var foreign = await Seed(_other);
        Authorize(_owner.ToString(), role);
        _client.DefaultRequestHeaders.Add("X-User-Id", _other.ToString());
        var page = await _client.GetFromJsonAsync<NotificationPage>(Route + $"?userId={_other}");
        Assert.Equal(id, Assert.Single(page!.Items).NotificationId);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(1, (await _client.GetFromJsonAsync<NotificationUnreadCount>(Route + "/unread-count"))!.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PatchAsync($"{Route}/{foreign}/read", JsonContent.Create(new { userId = _other }))).StatusCode);
        using var db = new AranDbContext(_options);
        Assert.False((await db.Notifications.SingleAsync(x => x.NotificationId == foreign)).IsRead);
    }

    [Fact]
    public async Task PaginationOrdersByTimeThenIdAndIsStable()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++) ids.Add(await Seed(_owner));
        _clock.Utc = _clock.Utc.AddMinutes(1);
        var newest = await Seed(_owner);
        Authorize(_owner.ToString());
        var expected = new[] { newest }.Concat(ids.OrderByDescending(x => x.ToString(), StringComparer.Ordinal)).ToArray();
        var first = await _client.GetFromJsonAsync<NotificationPage>(Route + "?pageSize=2");
        var second = await _client.GetFromJsonAsync<NotificationPage>(Route + "?page=2&pageSize=2");
        var repeat = await _client.GetFromJsonAsync<NotificationPage>(Route + "?pageSize=2");
        Assert.Equal(5, first!.TotalCount);
        Assert.Equal(expected.Take(2), first.Items.Select(x => x.NotificationId));
        Assert.Equal(expected.Skip(2).Take(2), second!.Items.Select(x => x.NotificationId));
        Assert.Equal(first.Items, repeat!.Items);
        Assert.Empty((await _client.GetFromJsonAsync<NotificationPage>(Route + "?page=10"))!.Items);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=1000001")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=invalid")]
    public async Task InvalidPaginationReturns400(string query)
    {
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(Route + "?" + query)).StatusCode);
    }

    [Fact]
    public async Task SingleAndBulkReadsAreIdempotentAndPreserveOriginalTimestamp()
    {
        var first = await Seed(_owner);
        var second = await Seed(_owner);
        var foreign = await Seed(_other);
        Authorize(_owner.ToString());
        var original = _clock.Utc.UtcDateTime;
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PatchAsync($"{Route}/{first}/read", null)).StatusCode);
        Assert.Equal(1, (await _client.GetFromJsonAsync<NotificationUnreadCount>(Route + "/unread-count"))!.Count);
        _clock.Utc = _clock.Utc.AddHours(1);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PatchAsync($"{Route}/{first}/read", null)).StatusCode);
        var bulkTime = _clock.Utc.UtcDateTime;
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PatchAsync(Route + "/read-all", null)).StatusCode);
        _clock.Utc = _clock.Utc.AddHours(1);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PatchAsync(Route + "/read-all", null)).StatusCode);
        Assert.Equal(0, (await _client.GetFromJsonAsync<NotificationUnreadCount>(Route + "/unread-count"))!.Count);
        using var db = new AranDbContext(_options);
        var items = await db.Notifications.ToDictionaryAsync(x => x.NotificationId);
        Assert.Equal(original, items[first].ReadAt);
        Assert.Equal(bulkTime, items[second].ReadAt);
        Assert.Equal(DateTimeKind.Utc, items[first].ReadAt!.Value.Kind);
        Assert.Equal(original, items[first].CreatedAt);
        Assert.False(items[foreign].IsRead);
        Assert.Null(items[foreign].ReadAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadUpdatesDoNotFlushStagedChangesAndParticipateInCallerTransaction(bool bulk)
    {
        var id = await Seed(_owner);
        using (var db = new AranDbContext(_options))
        {
            var service = Service(db, _owner.ToString());
            service.Stage(new(_owner, NotificationType.AccountUpdated));
            db.ServiceCategories.Add(new ServiceCategory { Name = "Uncommitted" });
            await using var transaction = await db.Database.BeginTransactionAsync();
            if (bulk) await service.MarkAllReadAsync();
            else Assert.True(await service.MarkReadAsync(id));
            Assert.Equal(1, await db.Notifications.CountAsync());
            Assert.Empty(await db.ServiceCategories.ToListAsync());
            Assert.True((await db.Notifications.AsNoTracking().SingleAsync()).IsRead);
            await transaction.RollbackAsync();
        }
        using var observer = new AranDbContext(_options);
        Assert.False((await observer.Notifications.SingleAsync()).IsRead);
        Assert.Empty(await observer.ServiceCategories.ToListAsync());
    }

    [Theory]
    [InlineData("bad-id", HttpStatusCode.BadRequest)]
    [InlineData("00000000-0000-0000-0000-000000000000", HttpStatusCode.BadRequest)]
    [InlineData("11111111-1111-1111-1111-111111111111", HttpStatusCode.NotFound)]
    public async Task InvalidAndMissingIdsHaveAppropriateStatus(string id, HttpStatusCode status)
    {
        Authorize(_owner.ToString());
        Assert.Equal(status, (await _client.PatchAsync($"{Route}/{id}/read", null)).StatusCode);
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/unread-count")]
    [InlineData("PATCH", "/11111111-1111-1111-1111-111111111111/read")]
    [InlineData("PATCH", "/read-all")]
    public async Task EveryEndpointRequiresValidJwtAndValidSubject(string method, string suffix)
    {
        async Task<HttpStatusCode> Send() => (await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), Route + suffix))).StatusCode;
        Assert.Equal(HttpStatusCode.Unauthorized, await Send());
        Authorize(_owner.ToString(), invalidSignature: true);
        Assert.Equal(HttpStatusCode.Unauthorized, await Send());
        Authorize(_owner.ToString(), expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, await Send());
        foreach (var subject in new string?[] { null, "invalid", Guid.Empty.ToString() })
        {
            Authorize(subject);
            Assert.Equal(HttpStatusCode.Forbidden, await Send());
        }
    }

    [Fact]
    public async Task AmbiguousOrUnauthenticatedSubjectsAreRejected()
    {
        using var db = new AranDbContext(_options);
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", _owner.ToString()), new Claim("sub", _other.ToString()) }, "test"));
        var service = new NotificationService(db, _clock, accessor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetUnreadCountAsync());
        accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", _owner.ToString()) }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.MarkAllReadAsync());
        accessor.HttpContext = null;
    }

    [Fact]
    public async Task SensitiveStoredTextIsNeverExposedAndCreationHasNoFreeTextInput()
    {
        var id = await Seed(_owner);
        const string unsafeText = "password=example; token=example; SOS location=12.345,67.890";
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE notifications SET title={unsafeText}, message={unsafeText} WHERE notification_id={id}");
        Authorize(_owner.ToString());
        var response = await _client.GetAsync(Route);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(unsafeText, text);
        Assert.DoesNotContain("12.345", text);
        Assert.DoesNotContain("password", text);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.NoCache);
        Assert.Equal(new[] { "EventId", "NotificationType", "ReferenceId", "UserId" }, typeof(NotificationWriteRequest).GetProperties().Select(x => x.Name).Order());
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.PostAsJsonAsync(Route, new { userId = _owner, message = unsafeText })).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.DeleteAsync(Route)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatabaseRejectsInconsistentReadState(bool isRead)
    {
        var id = await Seed(_owner);
        using var db = new AranDbContext(_options);
        DateTime? timestamp = isRead ? null : _clock.Utc.UtcDateTime;
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE notifications SET is_read={isRead}, read_at={timestamp} WHERE notification_id={id}"));
    }

    [Fact]
    public async Task EmptyInboxReturnsZeroAndBulkReadIsSafeAndNotCached()
    {
        Authorize(_owner.ToString());
        var page = await _client.GetFromJsonAsync<NotificationPage>(Route);
        Assert.Empty(page!.Items);
        Assert.Equal(0, page.TotalCount);
        Assert.Equal(0, (await _client.GetFromJsonAsync<NotificationUnreadCount>(Route + "/unread-count"))!.Count);
        var response = await _client.PatchAsync(Route + "/read-all", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.NoCache);
    }

    [Fact]
    public async Task MissingDeploymentReturnsSafe503()
    {
        using (var db = new AranDbContext(_options)) await db.Database.ExecuteSqlRawAsync("DROP TABLE notifications");
        Authorize(_owner.ToString());
        var response = await _client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("SQLite", await response.Content.ReadAsStringAsync());
    }

    private NotificationService Service(AranDbContext db, string? subject = null)
    {
        var accessor = new HttpContextAccessor();
        if (subject is not null) accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", subject) }, "test"))
        };
        return new NotificationService(db, _clock, accessor);
    }

    private async Task<Guid> Seed(Guid recipient)
    {
        using var scope = _host.Services.CreateScope();
        var id = scope.ServiceProvider.GetRequiredService<INotificationWriter>().Stage(new(recipient, NotificationType.AccountUpdated));
        await scope.ServiceProvider.GetRequiredService<AranDbContext>().SaveChangesAsync();
        return id;
    }

    private void Authorize(string? subject, string role = "normal_user", bool invalidSignature = false, bool expired = false)
    {
        var claims = new Dictionary<string, object> { ["role"] = role };
        if (subject is not null) claims["sub"] = subject;
        var key = invalidSignature ? new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) : _key;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "notification-tests", Audience = "notification-tests", Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-10), NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = expired ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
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
