using System.Security.Claims;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Aran.UnitTests;

public sealed class AdminDemotionTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly AranDbContext db;
    private readonly Guid adminId = Guid.NewGuid();
    private readonly Guid normalId = Guid.NewGuid();
    private readonly TimeProvider clock = TimeProvider.System;

    public AdminDemotionTests()
    {
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        db.Database.EnsureCreated();
        var user = new User { UserId = DemoteAdminCommand.TargetId, LoginIdentifier = DemoteAdminCommand.TargetEmail,
            NormalizedLoginIdentifier = DemoteAdminCommand.TargetEmail, AccountStatus = "active" };
        user.Credential = new UserCredential { User = user, PasswordHash = "existing-hash" };
        user.Profile = new UserProfile { User = user, DisplayName = "Existing" };
        db.Roles.AddRange(new Role { RoleId = adminId, RoleCode = "admin", Scope = "shared" },
            new Role { RoleId = normalId, RoleCode = "normal_user", Scope = "shared" });
        db.Users.Add(user);
        db.UserRoles.AddRange(new UserRole { UserId = user.UserId, RoleId = adminId },
            new UserRole { UserId = user.UserId, RoleId = normalId });
        db.SaveChanges();
    }

    [Fact]
    public async Task DemotionPreservesAccountAndRevokesSessionsAndAccess()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests",
            ["Jwt:SigningKey"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()) }).Build();
        var jwt = new JwtTokenService(config, clock);
        var sessions = new AdminSessionService(db, new AuditLogService(db, clock), clock, jwt);
        var sid = Guid.NewGuid();
        var credential = await sessions.CreateAsync(DemoteAdminCommand.TargetId, sid, default);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", DemoteAdminCommand.TargetId.ToString()),
            new Claim("sid", sid.ToString()), new Claim("role", "admin") }, "test"));
        var validator = new MobileSessionService(db, jwt, clock);
        Assert.True(await validator.ValidateAccessAsync(principal, default));
        await new AdminDemotionService(db, new AuditLogService(db, clock), clock).DemoteAsync();
        db.ChangeTracker.Clear();
        Assert.False(await validator.ValidateAccessAsync(principal, default));
        Assert.Null(await sessions.RefreshAsync(credential.RefreshToken, default));
        Assert.True((await db.AdminSessions.SingleAsync()).RevokedAtUtc.HasValue);
        Assert.True((await db.AdminSessionRefreshTokens.SingleAsync()).ConsumedAtUtc.HasValue);
        Assert.Equal(normalId, (await db.UserRoles.SingleAsync()).RoleId);
        Assert.Equal("existing-hash", (await db.UserCredentials.SingleAsync()).PasswordHash);
        Assert.Equal("Existing", (await db.UserProfiles.SingleAsync()).DisplayName);
        Assert.Equal("active", (await db.Users.SingleAsync()).AccountStatus);
        Assert.True(await db.AuditLogs.AnyAsync(x => x.Action == AuditAction.RoleRemoved));
        Assert.True(await db.AuditLogs.AnyAsync(x => x.NewValues != null && x.NewValues.Contains("adminSessionRevoked")));
    }

    [Fact]
    public async Task TargetMismatchAndAuditFailureLeaveRolesUnchanged()
    {
        var user = await db.Users.SingleAsync();
        user.NormalizedLoginIdentifier = "other@example.test";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new AdminDemotionService(db, new AuditLogService(db, clock), clock).DemoteAsync());
        user.NormalizedLoginIdentifier = DemoteAdminCommand.TargetEmail;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new AdminDemotionService(db, new FailingAudit(), clock).DemoteAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.UserRoles.CountAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("demote admin", false)]
    [InlineData("DEMOTE ADMIN", true)]
    public void ConfirmationRequiresExactText(string? value, bool expected) => Assert.Equal(expected, DemoteAdminCommand.IsConfirmation(value));

    private sealed class FailingAudit : IAuditLogWriter
    {
        public Guid Stage(AuditLogWriteRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException("audit failure");
    }

    public void Dispose() { db.Dispose(); connection.Dispose(); }
}
