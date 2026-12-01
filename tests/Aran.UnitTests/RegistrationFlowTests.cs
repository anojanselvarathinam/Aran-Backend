using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed class RegistrationFlowTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly PasswordHashingService _passwords = new();
    private readonly IEmailOtpService _otp;
    private readonly FakeSender _sender = new();
    private readonly RegistrationService _service;

    public RegistrationFlowTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        _db.Roles.Add(new Role { RoleCode = "normal_user", Scope = "shared" });
        _db.SaveChanges();
        _otp = new EmailOtpService(Options.Create(new OtpOptions { HashingKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()) }));
        _service = new RegistrationService(_db, _passwords, _otp, _sender, NullLogger<RegistrationService>.Instance);
    }

    private static RegisterRequest Request(string email = "new@example.com") => new()
    {
        Email = email, Password = "ValidPassword123!", DisplayName = "New User", Role = "normal_user",
        MobileNumber = "077 123 4567", AcceptTerms = true, AcceptPrivacy = true
    };

    [Fact]
    public async Task RegistrationRequiresVerificationAndPersistsConsent()
    {
        var result = await _service.RegisterAsync(Request(), default);
        Assert.Equal(RegistrationResultKind.Created, result.Kind);
        Assert.Equal("pending", result.Response!.AccountStatus);
        Assert.True(result.Response.VerificationRequired);
        _db.ChangeTracker.Clear();
        var user = await _db.Users.Include(x => x.Profile).SingleAsync();
        Assert.Equal("+94771234567", user.Profile!.MobileNumber);
        Assert.NotNull(user.Profile.TermsAcceptedAtUtc);
        Assert.NotNull(user.Profile.PrivacyAcceptedAtUtc);
        Assert.Equal(LoginResultKind.AuthenticationFailed, (await new LoginService(_db, _passwords)
            .LoginAsync(new LoginRequest { Email = "new@example.com", Password = "ValidPassword123!" }, default)).Kind);
    }

    [Theory]
    [InlineData("12345", true, true)]
    [InlineData("0771234567", false, true)]
    [InlineData("0771234567", true, false)]
    public async Task InvalidMobileOrMissingConsentRejected(string mobile, bool terms, bool privacy)
    {
        var request = new RegisterRequest { Email = "new@example.com", Password = "ValidPassword123!",
            DisplayName = "New User", Role = "normal_user", MobileNumber = mobile,
            AcceptTerms = terms, AcceptPrivacy = privacy };
        Assert.Equal(RegistrationResultKind.InvalidInput, (await _service.RegisterAsync(request, default)).Kind);
        Assert.Empty(_db.Users);
    }

    [Fact]
    public async Task DuplicateEmailAndAdminRoleRejected()
    {
        await _service.RegisterAsync(Request(), default);
        Assert.Equal(RegistrationResultKind.Conflict, (await _service.RegisterAsync(Request("NEW@example.com"), default)).Kind);
        var admin = new RegisterRequest { Email = "admin@example.com", Password = "ValidPassword123!",
            DisplayName = "Admin", Role = "admin", MobileNumber = "0771234567", AcceptTerms = true, AcceptPrivacy = true };
        Assert.Equal(RegistrationResultKind.InvalidRole, (await _service.RegisterAsync(admin, default)).Kind);
    }

    [Fact]
    public async Task CorrectOtpActivatesOnceAndAllowsPasswordLogin()
    {
        await _service.RegisterAsync(Request(), default);
        _db.ChangeTracker.Clear();
        Assert.False(await _service.VerifyOtpAsync("new@example.com", "000000", default));
        Assert.True(await _service.VerifyOtpAsync("new@example.com", _sender.Code!, default));
        Assert.False(await _service.VerifyOtpAsync("new@example.com", _sender.Code!, default));
        Assert.Equal(LoginResultKind.Authenticated, (await new LoginService(_db, _passwords)
            .LoginAsync(new LoginRequest { Email = "new@example.com", Password = "ValidPassword123!" }, default)).Kind);
    }

    [Fact]
    public async Task ExpiredCodeRejectedAndResendRotatesCodeAfterCooldown()
    {
        await _service.RegisterAsync(Request(), default);
        _db.ChangeTracker.Clear();
        var first = _sender.Code!;
        await _service.ResendOtpAsync("new@example.com", default);
        Assert.Equal(first, _sender.Code);
        await _db.RegistrationOtpChallenges.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-2))
            .SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        _db.ChangeTracker.Clear();
        Assert.False(await _service.VerifyOtpAsync("new@example.com", first, default));
        await _service.ResendOtpAsync("new@example.com", default);
        _db.ChangeTracker.Clear();
        Assert.False(await _service.VerifyOtpAsync("new@example.com", first, default));
        Assert.True(await _service.VerifyOtpAsync("new@example.com", _sender.Code!, default));
    }

    [Fact]
    public async Task ExistingActiveAccountStillLogsIn()
    {
        var user = new User { LoginIdentifier = "old@example.com", NormalizedLoginIdentifier = "old@example.com", AccountStatus = "active" };
        user.Credential = new UserCredential { User = user, PasswordHash = _passwords.HashPassword("ValidPassword123!") };
        user.Profile = new UserProfile { User = user, DisplayName = "Existing" };
        user.UserRoles.Add(new UserRole { User = user, RoleId = _db.Roles.Single().RoleId });
        _db.Users.Add(user); await _db.SaveChangesAsync(); _db.ChangeTracker.Clear();
        Assert.Equal(LoginResultKind.Authenticated, (await new LoginService(_db, _passwords)
            .LoginAsync(new LoginRequest { Email = "old@example.com", Password = "ValidPassword123!" }, default)).Kind);
    }

    private sealed class FakeSender : IEmailSender
    {
        public string? Code { get; private set; }
        public Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        {
            Code = System.Text.RegularExpressions.Regex.Match(messageBody, "[0-9]{6}").Value;
            return Task.CompletedTask;
        }
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }
}
