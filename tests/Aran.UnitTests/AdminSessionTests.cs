using System.Security.Claims;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aran.UnitTests;

public sealed class AdminSessionTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly TestClock _clock = new();
    private readonly JwtTokenService _jwt;
    private readonly AdminSessionService _sessions;
    private readonly Guid _admin01 = Guid.NewGuid();
    private readonly Guid _admin02 = Guid.NewGuid();

    public AdminSessionTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        var role = new Role { RoleId = Guid.NewGuid(), RoleCode = "admin", Scope = "shared" };
        var users = new[] { NewUser(_admin01, "admin01@example.test"), NewUser(_admin02, "admin02@example.test") };
        _db.Add(role);
        _db.AddRange(users);
        _db.UserRoles.AddRange(users.Select(x => new UserRole { UserId = x.UserId, RoleId = role.RoleId }));
        _db.SaveChanges();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "session-tests", ["Jwt:Audience"] = "session-tests",
            ["Jwt:SigningKey"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray())
        }).Build();
        _jwt = new JwtTokenService(configuration, _clock);
        _sessions = new AdminSessionService(_db, new AuditLogService(_db, _clock), _clock, _jwt);
    }

    [Fact]
    public async Task PasswordAndOtpAdminAuthenticationBothCreatePersistedSessions()
    {
        var login = new FakeLogin(LoginResult.Succeeded(_admin01, [new LoginRole("admin", "shared")]));
        var otp = new FakeOtp(LoginResult.Succeeded(_admin02, [new LoginRole("admin", "shared")]));
        var controller = new AuthenticationController(login, new FakeOtpRequest(), otp, _jwt,
            NullLogger<AuthenticationController>.Instance, _sessions);
        var passwordResult = await controller.Login(new LoginRequest { Email = "admin01@example.test", Password = "secret" }, default);
        var otpResult = await controller.VerifyEmailOtp(new EmailOtpVerifyRequest { Email = "admin02@example.test", Otp = "123456" }, default);
        var passwordResponse = Assert.IsType<LoginResponse>(Assert.IsType<OkObjectResult>(passwordResult.Result).Value);
        var otpResponse = Assert.IsType<LoginResponse>(Assert.IsType<OkObjectResult>(otpResult.Result).Value);
        Assert.NotNull(passwordResponse.RefreshToken);
        Assert.NotNull(otpResponse.RefreshToken);
        Assert.Equal(2, await _db.AdminSessions.CountAsync());
        Assert.Equal(2, await _db.AdminSessionRefreshTokens.CountAsync());
        Assert.NotEqual(passwordResponse.RefreshToken, otpResponse.RefreshToken);

        var normalUser = NewUser(Guid.NewGuid(), "user@example.test");
        var normalRole = new Role { RoleCode = "normal_user", Scope = "shared" };
        _db.Users.Add(normalUser);
        _db.UserRoles.Add(new UserRole { UserId = normalUser.UserId, Role = normalRole });
        await _db.SaveChangesAsync();
        var normalController = new AuthenticationController(
            new FakeLogin(LoginResult.Succeeded(normalUser.UserId, [new LoginRole("normal_user", "shared")])),
            new FakeOtpRequest(), new FakeOtp(LoginResult.Failed()), _jwt,
            NullLogger<AuthenticationController>.Instance, _sessions, new MobileSessionService(_db, _jwt, _clock));
        var normal = await normalController.Login(new LoginRequest { Email = "user@example.test", Password = "secret" }, default);
        var normalResponse = Assert.IsType<LoginResponse>(Assert.IsType<OkObjectResult>(normal.Result).Value);
        Assert.NotNull(normalResponse.RefreshToken);
        Assert.Single(await _db.MobileSessions.ToListAsync());
        Assert.Equal(2, await _db.AdminSessions.CountAsync());
    }

    [Fact]
    public async Task TwoAdminsGetIndependentSessionsAndRotatingHashOnlyRefreshCredentials()
    {
        var firstJwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var secondJwt = _jwt.GenerateAccessToken(_admin02, [new LoginRole("admin", "shared")]);
        Assert.NotEqual(firstJwt.AdminSessionId, secondJwt.AdminSessionId);
        var first = await _sessions.CreateAsync(_admin01, firstJwt.AdminSessionId!.Value, default);
        var second = await _sessions.CreateAsync(_admin02, secondJwt.AdminSessionId!.Value, default);
        var stored = await _db.AdminSessions.Include(x => x.RefreshTokens).OrderBy(x => x.UserId).ToArrayAsync();
        Assert.Equal(2, stored.Length);
        Assert.NotEqual(first.RefreshToken, stored[0].RefreshTokens.Single().TokenHash);
        Assert.Equal(64, stored[0].RefreshTokens.Single().TokenHash.Length);
        Assert.Equal(_clock.Utc.UtcDateTime.AddHours(24), stored[0].AbsoluteExpiresAtUtc);
        Assert.Equal(_clock.Utc.UtcDateTime, stored[0].LastActivityAtUtc);

        var rotated = await _sessions.RefreshAsync(first.RefreshToken, default);
        Assert.NotNull(rotated);
        Assert.NotEqual(first.RefreshToken, rotated!.RefreshToken);
        Assert.True(rotated.AccessExpiresAtUtc <= _clock.Utc.AddMinutes(15));
        Assert.Null(await _sessions.RefreshAsync(first.RefreshToken, default));
        Assert.NotNull(await _db.AdminSessions.SingleAsync(x => x.SessionId == secondJwt.AdminSessionId));
        Assert.NotNull(await _sessions.RefreshAsync(second.RefreshToken, default));
        Assert.Equal("refresh_reuse", (await _db.AdminSessions.SingleAsync(x => x.SessionId == firstJwt.AdminSessionId)).RevocationReason);
    }

    [Fact]
    public async Task ActivityAloneResetsInactivityAndRefreshDoesNot()
    {
        var jwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var credentials = await _sessions.CreateAsync(_admin01, jwt.AdminSessionId!.Value, default);
        var principal = AdminPrincipal(_admin01, jwt.AdminSessionId.Value);
        _clock.Utc = _clock.Utc.AddMinutes(29);
        var rotated = await _sessions.RefreshAsync(credentials.RefreshToken, default);
        Assert.NotNull(rotated);
        Assert.Equal(AtMinutes(0), (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).LastActivityAtUtc);
        Assert.True(await _sessions.RecordActivityAsync(principal, default));
        Assert.Equal(AtMinutes(29), (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).LastActivityAtUtc);
        _clock.Utc = _clock.Utc.AddMinutes(29);
        var renewed = await _sessions.RefreshAsync(rotated!.RefreshToken, default);
        Assert.NotNull(renewed);
        Assert.Equal(AtMinutes(29), (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).LastActivityAtUtc);
        _clock.Utc = _clock.Utc.AddMinutes(30);
        Assert.Null(await _sessions.RefreshAsync(renewed!.RefreshToken, default));
    }

    [Fact]
    public async Task MeaningfulActivityCanSustainAWorkingDayButNeverBeyondTwentyFourHours()
    {
        var jwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var credential = await _sessions.CreateAsync(_admin01, jwt.AdminSessionId!.Value, default);
        var principal = AdminPrincipal(_admin01, jwt.AdminSessionId.Value);
        var refresh = credential.RefreshToken;
        for (var i = 0; i < 49; i++)
        {
            Assert.True(await _sessions.RecordActivityAsync(principal, default));
            _clock.Utc = _clock.Utc.AddMinutes(29);
            var renewed = await _sessions.RefreshAsync(refresh, default);
            Assert.NotNull(renewed);
            refresh = renewed!.RefreshToken;
        }
        Assert.True(await _sessions.RecordActivityAsync(principal, default));
        _clock.Utc = _clock.Utc.AddMinutes(18);
        var finalRenewal = await _sessions.RefreshAsync(refresh, default);
        Assert.NotNull(finalRenewal);
        Assert.Equal(credential.AbsoluteExpiresAtUtc, finalRenewal!.AbsoluteExpiresAtUtc);
        Assert.True(finalRenewal.AccessExpiresAtUtc <= credential.AbsoluteExpiresAtUtc);
        _clock.Utc = _clock.Utc.AddMinutes(1);
        Assert.Null(await _sessions.RefreshAsync(finalRenewal.RefreshToken, default));
    }

    [Fact]
    public async Task LogoutIsIdempotentAndOnlyRevokesTheCurrentSession()
    {
        var firstJwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var secondJwt = _jwt.GenerateAccessToken(_admin02, [new LoginRole("admin", "shared")]);
        await _sessions.CreateAsync(_admin01, firstJwt.AdminSessionId!.Value, default);
        var secondCredentials = await _sessions.CreateAsync(_admin02, secondJwt.AdminSessionId!.Value, default);
        var firstPrincipal = AdminPrincipal(_admin01, firstJwt.AdminSessionId.Value);
        Assert.False(await _sessions.LogoutAsync(AdminPrincipal(_admin02, firstJwt.AdminSessionId.Value), default));
        Assert.False(await _sessions.LogoutAsync(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", _admin01.ToString()), new Claim("role", "admin")], "test")), default));
        Assert.True(await _sessions.LogoutAsync(firstPrincipal, default));
        Assert.True(await _sessions.LogoutAsync(firstPrincipal, default));
        var first = await _db.AdminSessions.SingleAsync(x => x.SessionId == firstJwt.AdminSessionId);
        var second = await _db.AdminSessions.SingleAsync(x => x.SessionId == secondJwt.AdminSessionId);
        Assert.Equal("logout", first.RevocationReason);
        Assert.Null(second.RevokedAtUtc);
        Assert.NotNull(await _sessions.RefreshAsync(secondCredentials.RefreshToken, default));
    }

    [Fact]
    public async Task InactiveAndRemovedAdminRolesCannotRefreshOrRecordActivity()
    {
        var jwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var credential = await _sessions.CreateAsync(_admin01, jwt.AdminSessionId!.Value, default);
        _clock.Utc = _clock.Utc.AddMinutes(30);
        Assert.Null(await _sessions.RefreshAsync(credential.RefreshToken, default));
        Assert.False(await _sessions.RecordActivityAsync(AdminPrincipal(_admin01, jwt.AdminSessionId.Value), default));
        Assert.Equal("inactivity", (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).RevocationReason);
    }

    [Fact]
    public async Task AbsoluteLifetimeCapsRefreshAndInactiveAccountsCannotUseRefresh()
    {
        var jwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var credential = await _sessions.CreateAsync(_admin01, jwt.AdminSessionId!.Value, default);
        _clock.Utc = _clock.Utc.AddHours(24);
        Assert.Null(await _sessions.RefreshAsync(credential.RefreshToken, default));
        Assert.Equal("absolute_expiry", (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).RevocationReason);

        var otherJwt = _jwt.GenerateAccessToken(_admin02, [new LoginRole("admin", "shared")]);
        var other = await _sessions.CreateAsync(_admin02, otherJwt.AdminSessionId!.Value, default);
        _db.Users.Single(x => x.UserId == _admin02).AccountStatus = "inactive";
        await _db.SaveChangesAsync();
        Assert.Null(await _sessions.RefreshAsync(other.RefreshToken, default));
    }

    [Fact]
    public async Task RemovedAdminRoleRejectsActivityAndRefresh()
    {
        var jwt = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        var credential = await _sessions.CreateAsync(_admin01, jwt.AdminSessionId!.Value, default);
        var assignment = await _db.UserRoles.SingleAsync(x => x.UserId == _admin01);
        _db.UserRoles.Remove(assignment);
        await _db.SaveChangesAsync();
        Assert.False(await _sessions.RecordActivityAsync(AdminPrincipal(_admin01, jwt.AdminSessionId.Value), default));
        Assert.Null(await _sessions.RefreshAsync(credential.RefreshToken, default));
        Assert.Equal("account_ineligible", (await _db.AdminSessions.SingleAsync(x => x.SessionId == jwt.AdminSessionId)).RevocationReason);
    }

    [Fact]
    public async Task IssuedJwtClaimsCanRecordAdminActivity()
    {
        var token = _jwt.GenerateAccessToken(_admin01, [new LoginRole("admin", "shared")]);
        await _sessions.CreateAsync(_admin01, token.AdminSessionId!.Value, default);
        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ReadJsonWebToken(token.AccessToken);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(jwt.Claims, "test"));
        Assert.True(await new MobileSessionService(_db, _jwt, _clock).ValidateAccessAsync(principal, default));
        Assert.True(await _sessions.RecordActivityAsync(principal, default));
    }

    private static User NewUser(Guid id, string email) => new()
    {
        UserId = id, LoginIdentifier = email, NormalizedLoginIdentifier = email, AccountStatus = "active"
    };

    private ClaimsPrincipal AdminPrincipal(Guid userId, Guid sessionId) => new(new ClaimsIdentity(
    [new Claim("sub", userId.ToString()), new Claim("sid", sessionId.ToString()), new Claim("role", "admin"),
     new Claim("role_scopes", "{\"roleCode\":\"admin\",\"scope\":\"shared\"}")], "test"));

    private static DateTime AtMinutes(int offsetMinutes) => new DateTime(2026, 12, 1, 5, 0, 0, DateTimeKind.Utc).AddMinutes(offsetMinutes);

    private sealed class FakeLogin(LoginResult result) : ILoginService
    {
        public Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class FakeOtp(LoginResult result) : Aran.Api.Services.IEmailOtpVerificationService
    {
        public Task<LoginResult> VerifyAsync(string? email, string? otp, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class FakeOtpRequest : Aran.Api.Services.IEmailOtpRequestService
    {
        public Task RequestOtpAsync(string? email, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}
