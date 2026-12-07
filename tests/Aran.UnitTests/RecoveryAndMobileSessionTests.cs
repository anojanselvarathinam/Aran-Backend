using System.Security.Claims;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;
using System.ComponentModel.DataAnnotations;

namespace Aran.UnitTests;

public sealed class RecoveryAndMobileSessionTests : IDisposable
{
    private readonly SqliteConnection _connection = new($"Data Source=MobileAuth-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=15");
    private readonly AranDbContext _db;
    private readonly TestClock _clock = new();
    private readonly Sender _sender = new();
    private readonly EmailOtpService _otp;
    private readonly PasswordHashingService _passwords = new();
    private readonly PasswordRecoveryService _recovery;
    private readonly MobileSessionService _mobile;
    private readonly JwtTokenService _jwt;
    private readonly Guid _user = Guid.NewGuid();
    private const string Email = "member@example.test", OldPassword = "OldPassword123!", NewPassword = "NewPassword456!";

    public RecoveryAndMobileSessionTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        var role = new Role { RoleCode = "normal_user", Scope = "shared" };
        var user = new User { UserId = _user, LoginIdentifier = Email, NormalizedLoginIdentifier = Email, AccountStatus = "active" };
        user.Credential = new() { PasswordHash = _passwords.HashPassword(OldPassword), User = user };
        user.UserRoles.Add(new() { User = user, Role = role });
        _db.Users.Add(user); _db.SaveChanges(); _db.ChangeTracker.Clear();
        var key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(x => (byte)x).ToArray());
        _otp = new(Options.Create(new OtpOptions { HashingKey = key }));
        _jwt = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests", ["Jwt:SigningKey"] = key }).Build(), _clock);
        _mobile = new(_db, _jwt, _clock);
        _recovery = new(_db, _otp, _sender, _passwords, _clock);
    }

    [Fact]
    public async Task RecoveryRequestUsesSamePublicResponseForKnownAndUnknownEmail()
    {
        var controller = new PasswordRecoveryController(_recovery, NullLogger<PasswordRecoveryController>.Instance);
        var known = Assert.IsType<AcceptedResult>(await controller.RequestRecovery(new() { Email = Email }, default));
        var unknown = Assert.IsType<AcceptedResult>(await controller.RequestRecovery(new() { Email = "absent@example.test" }, default));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(known.Value), System.Text.Json.JsonSerializer.Serialize(unknown.Value));
        Assert.Equal(1, _sender.Count);
        var challenge = await _db.PasswordRecoveryChallenges.AsNoTracking().SingleAsync();
        Assert.Equal(32, challenge.OtpHash.Length);
        Assert.False(_otp.Verify(_user, _sender.Code, challenge.OtpHash));
        Assert.False(_otp.VerifyRegistration(_user, _sender.Code, challenge.OtpHash));
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void ResetPasswordLengthIsEightThrough128(int length, bool valid)
    {
        var request = new ResetPasswordRequest { ResetToken = "token", NewPassword = new string('A', length) };
        Assert.Equal(valid, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Fact]
    public async Task FailedRecoveryDeliveryAllowsBoundedRetryAndPreservesAttempts()
    {
        _sender.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Request());
        Assert.Null((await _db.PasswordRecoveryChallenges.AsNoTracking().SingleAsync()).SentAtUtc);
        await Request();
        Assert.Equal(1, _sender.Count);
        _clock.Utc = _clock.Utc.AddSeconds(31);
        _sender.Fail = false;
        await Request();
        Assert.Equal(2, _sender.Count);
        Assert.NotNull(await _recovery.VerifyAsync(Email, _sender.Code, default));
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("inactive")]
    [InlineData("suspended")]
    public async Task RecoveryCannotActivateOrBypassRestrictedAccounts(string status)
    {
        await _db.Users.ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, status));
        await _recovery.RequestAsync(Email, default);
        Assert.Equal(0, _sender.Count);
        Assert.Null(await _recovery.VerifyAsync(Email, "123456", default));
        Assert.Equal(status, await _db.Users.Select(x => x.AccountStatus).SingleAsync());
    }

    [Fact]
    public async Task IncorrectOtpLocksAfterFiveAttempts()
    {
        await Request();
        var wrong = _sender.Code == "000000" ? "000001" : "000000";
        for (var i = 0; i < 5; i++) { Assert.Null(await _recovery.VerifyAsync(Email, wrong, default)); _db.ChangeTracker.Clear(); }
        Assert.Null(await _recovery.VerifyAsync(Email, _sender.Code, default));
        Assert.Equal(5, await _db.PasswordRecoveryChallenges.Select(x => x.FailedAttempts).SingleAsync());
    }

    [Fact]
    public async Task ExpiryCooldownAndResendAreEnforced()
    {
        await Request();
        var firstHash = (await _db.PasswordRecoveryChallenges.AsNoTracking().SingleAsync()).OtpHash;
        await Request(); Assert.Equal(1, _sender.Count);
        _clock.Utc = _clock.Utc.AddMinutes(6);
        Assert.Null(await _recovery.VerifyAsync(Email, _sender.Code, default));
        await Request(); Assert.Equal(2, _sender.Count);
        Assert.NotNull(await _recovery.VerifyAsync(Email, _sender.Code, default));
    }

    [Fact]
    public async Task VerifiedOtpIsSingleUseAndResetTokenIsStoredHashed()
    {
        var token = await Authorization();
        _db.ChangeTracker.Clear();
        Assert.Null(await _recovery.VerifyAsync(Email, _sender.Code, default));
        var row = await _db.PasswordResetTokens.SingleAsync();
        Assert.NotEqual(token.ResetToken, row.TokenHash);
        Assert.Equal(64, row.TokenHash.Length);
        Assert.Equal(_clock.Utc.AddMinutes(10), token.ExpiresAtUtc);
    }

    [Fact]
    public async Task PasswordResetRejectsOldPasswordAndRevokesMobileAndAdminSessionsAndLoginOtp()
    {
        var session = (await _mobile.CreateAsync(_user, null, default))!;
        var now = _clock.Utc.UtcDateTime;
        _db.AdminSessions.Add(new() { SessionId = Guid.NewGuid(), UserId = _user, CreatedAtUtc = now,
            LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddDays(1) });
        var loginOtp = _otp.Generate(_user);
        _db.EmailOtpChallenges.Add(new() { UserId = _user, OtpHash = loginOtp.OtpHash, CreatedAt = _clock.Utc, ExpiresAt = _clock.Utc.AddMinutes(5) });
        await _db.SaveChangesAsync(); _db.ChangeTracker.Clear();
        var auth = await Authorization();
        Assert.True(await Reset(auth.ResetToken));
        _db.ChangeTracker.Clear();
        Assert.False(await Reset(auth.ResetToken));
        Assert.Equal(LoginResultKind.AuthenticationFailed, (await Login(OldPassword)).Kind);
        Assert.Equal(LoginResultKind.Authenticated, (await Login(NewPassword)).Kind);
        Assert.False(await _mobile.ValidateAccessAsync(Principal(session), default));
        Assert.Null(await _mobile.RefreshAsync(session.RefreshToken!, default));
        Assert.NotNull((await _db.AdminSessions.SingleAsync()).RevokedAtUtc);
        Assert.NotNull((await _db.EmailOtpChallenges.SingleAsync()).ConsumedAt);
        Assert.Equal("active", await _db.Users.Select(x => x.AccountStatus).SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidOrExpiredResetTokenFails(bool expired)
    {
        var auth = await Authorization();
        if (expired) _clock.Utc = _clock.Utc.AddMinutes(11);
        Assert.False(await Reset(expired ? auth.ResetToken : "reset.invalid"));
        Assert.Equal(LoginResultKind.Authenticated, (await Login(OldPassword)).Kind);
    }

    [Fact]
    public async Task ResetValidatesExistingPasswordPolicy()
    {
        var auth = await Authorization();
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() =>
            _recovery.ResetAsync(new() { ResetToken = auth.ResetToken, NewPassword = "short" }, default));
    }

    [Fact]
    public async Task NewRecoverySupersedesOldResetToken()
    {
        var auth = await Authorization();
        _clock.Utc = _clock.Utc.AddMinutes(2); await Request();
        Assert.False(await Reset(auth.ResetToken));
    }

    [Fact]
    public async Task MobileLoginRefreshRotationAndReplayRevokeWholeSession()
    {
        var first = (await _mobile.CreateAsync(_user, null, default))!;
        Assert.NotNull(first.RefreshToken);
        Assert.Equal(_clock.Utc.AddMinutes(15), first.ExpiresAtUtc);
        Assert.Equal(_clock.Utc.AddDays(30), first.AbsoluteExpiresAtUtc);
        Assert.True(await _mobile.ValidateAccessAsync(Principal(first), default));
        Assert.DoesNotContain(first.RefreshToken!, (await _db.MobileRefreshTokens.SingleAsync()).TokenHash);
        _db.ChangeTracker.Clear();
        var second = (await _mobile.RefreshAsync(first.RefreshToken!, default))!;
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        _db.ChangeTracker.Clear();
        Assert.Null(await _mobile.RefreshAsync(first.RefreshToken!, default));
        Assert.False(await _mobile.ValidateAccessAsync(Principal(second), default));
        Assert.Null(await _mobile.RefreshAsync(second.RefreshToken!, default));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("expired")]
    [InlineData("inactive")]
    [InlineData("suspended")]
    [InlineData("role_removed")]
    [InlineData("admin")]
    public async Task RefreshRechecksTokenAccountAndRoles(string condition)
    {
        var first = (await _mobile.CreateAsync(_user, null, default))!;
        _db.ChangeTracker.Clear();
        if (condition == "expired") _clock.Utc = _clock.Utc.AddDays(31);
        if (condition is "inactive" or "suspended") await _db.Users.ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountStatus, condition));
        if (condition == "role_removed") await _db.UserRoles.ExecuteDeleteAsync();
        if (condition == "admin")
        {
            var role = new Role { RoleCode = "admin", Scope = "shared" };
            _db.UserRoles.Add(new() { UserId = _user, Role = role }); await _db.SaveChangesAsync();
        }
        Assert.Null(await _mobile.RefreshAsync(condition == "invalid" ? "mobile.invalid" : first.RefreshToken!, default));
    }

    [Fact]
    public async Task LogoutRevokesAccessAndRefresh()
    {
        var first = (await _mobile.CreateAsync(_user, null, default))!;
        Assert.True(await _mobile.LogoutAsync(Principal(first), default));
        Assert.False(await _mobile.ValidateAccessAsync(Principal(first), default));
        Assert.Null(await _mobile.RefreshAsync(first.RefreshToken!, default));
    }

    [Fact]
    public async Task LoginSnapshotCannotEstablishSessionAfterPasswordReset()
    {
        var login = await Login(OldPassword);
        var auth = await Authorization(); Assert.True(await Reset(auth.ResetToken));
        Assert.Null(await _mobile.CreateAsync(_user, login.CredentialVersion, default));
    }

    [Fact]
    public async Task MobileTokensCannotBecomeAdminSessionsOrUseOtherPurposes()
    {
        var auth = await Authorization();
        Assert.Null(await _mobile.RefreshAsync(auth.ResetToken, default));
        Assert.Throws<ArgumentException>(() => _jwt.GenerateAccessToken(_user, [new("admin", "shared")], mobileSessionId: Guid.NewGuid()));
        var plain = _jwt.GenerateAccessToken(_user, [new("normal_user", "shared")]);
        Assert.False(await _mobile.ValidateAccessAsync(new ClaimsPrincipal(new ClaimsIdentity(new JsonWebToken(plain.AccessToken).Claims, "test")), default));
    }

    [Fact]
    public async Task ConcurrentRefreshHasOneWinnerAndReplayRevokesItsCredentials()
    {
        var first = (await _mobile.CreateAsync(_user, null, default))!;
        using var barrier = new Barrier(2);
        async Task<LoginResponse?> Attempt()
        {
            await using var connection = new SqliteConnection(_connection.ConnectionString);
            await connection.OpenAsync(); SqliteTestCompatibility.Register(connection);
            await using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(connection)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await new MobileSessionService(db, _jwt, _clock).RefreshAsync(first.RefreshToken!, default);
        }
        var results = await Task.WhenAll(Task.Run(Attempt), Task.Run(Attempt));
        var winner = Assert.Single(results, x => x is not null)!;
        Assert.False(await _mobile.ValidateAccessAsync(Principal(winner), default));
        Assert.Null(await _mobile.RefreshAsync(winner.RefreshToken!, default));
    }

    [Fact]
    public async Task ConcurrentPasswordResetConsumesAuthorizationOnce()
    {
        var auth = await Authorization();
        using var barrier = new Barrier(2);
        async Task<bool> Attempt()
        {
            await using var connection = new SqliteConnection(_connection.ConnectionString);
            await connection.OpenAsync(); SqliteTestCompatibility.Register(connection);
            await using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(connection)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await new PasswordRecoveryService(db, _otp, _sender, _passwords, _clock)
                .ResetAsync(new() { ResetToken = auth.ResetToken, NewPassword = NewPassword }, default);
        }
        var results = await Task.WhenAll(Task.Run(Attempt), Task.Run(Attempt));
        Assert.Single(results, x => x);
    }

    [Theory]
    [InlineData(Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Pending)]
    [InlineData(Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Rejected)]
    public async Task PendingOrRejectedIdentityNeverGetsProviderRoleInMobileToken(Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus state)
    {
        _db.UserRoles.Add(new() { UserId = _user, Role = new Role { RoleCode = "service_provider", Scope = "nearfix" } });
        _db.Providers.Add(new() { UserId = _user, DisplayName = "Applicant", VerificationStatus = state });
        await _db.SaveChangesAsync();
        var session = (await _mobile.CreateAsync(_user, null, default))!;
        Assert.DoesNotContain("service_provider", session.Roles);
        var refreshed = (await _mobile.RefreshAsync(session.RefreshToken!, default))!;
        Assert.DoesNotContain("service_provider", refreshed.Roles);
    }

    [Fact]
    public async Task RevokedRoleImmediatelyInvalidatesAccessToken()
    {
        var session = (await _mobile.CreateAsync(_user, null, default))!;
        await _db.UserRoles.ExecuteDeleteAsync();
        Assert.False(await _mobile.ValidateAccessAsync(Principal(session), default));
    }

    private async Task Request() { _db.ChangeTracker.Clear(); await _recovery.RequestAsync(Email, default); _db.ChangeTracker.Clear(); }
    private async Task<PasswordResetAuthorization> Authorization() { await Request(); return (await _recovery.VerifyAsync(Email, _sender.Code, default))!; }
    private Task<bool> Reset(string token) => _recovery.ResetAsync(new() { ResetToken = token, NewPassword = NewPassword }, default);
    private Task<LoginResult> Login(string password) => new LoginService(_db, _passwords).LoginAsync(new() { Email = Email, Password = password }, default);
    private static ClaimsPrincipal Principal(LoginResponse response) => new(new ClaimsIdentity(new JsonWebToken(response.AccessToken).Claims, "test"));
    private sealed class TestClock : TimeProvider { public DateTimeOffset Utc = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Utc; }
    private sealed class Sender : IEmailSender
    {
        public string Code = ""; public int Count;
        public bool Fail;
        public Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        { Count++; if (Fail) throw new InvalidOperationException("Simulated delivery failure");
          Code = System.Text.RegularExpressions.Regex.Match(messageBody, "[0-9]{6}").Value; return Task.CompletedTask; }
    }
    public void Dispose() { _db.Dispose(); _connection.Dispose(); }
}
