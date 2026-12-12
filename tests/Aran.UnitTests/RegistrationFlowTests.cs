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
using System.ComponentModel.DataAnnotations;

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
        _db.Roles.Add(new Role { RoleCode = "service_provider", Scope = "nearfix" });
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
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void RegistrationPasswordLengthIsEightThrough128(int length, bool valid)
    {
        var request = new RegisterRequest { Email = "new@example.com", Password = new string('A', length),
            DisplayName = "New User", Role = "normal_user" };
        Assert.Equal(valid, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Fact]
    public async Task FailedDeliveryRetriesAfterShortReservationWithoutImmediateResend()
    {
        _sender.Fail = true;
        await _service.RegisterAsync(Request(), default);
        _db.ChangeTracker.Clear();
        Assert.Null((await _db.RegistrationOtpChallenges.AsNoTracking().SingleAsync()).SentAt);
        await _service.ResendOtpAsync("new@example.com", default);
        Assert.Equal(1, _sender.Count);
        await _db.RegistrationOtpChallenges.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddSeconds(-31)));
        _db.ChangeTracker.Clear();
        _sender.Fail = false;
        await _service.ResendOtpAsync("new@example.com", default);
        _db.ChangeTracker.Clear();
        Assert.Equal(2, _sender.Count);
        Assert.NotNull((await _db.RegistrationOtpChallenges.AsNoTracking().SingleAsync()).SentAt);
        Assert.True(await _service.VerifyOtpAsync("new@example.com", _sender.Code!, default));
    }

    [Fact]
    public async Task FailedResendPreservesVerificationAttemptsAndSuccessfulRetryResetsThem()
    {
        await _service.RegisterAsync(Request(), default);
        _db.ChangeTracker.Clear();
        Assert.False(await _service.VerifyOtpAsync("new@example.com", "000000", default));
        await _db.RegistrationOtpChallenges.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-2))
            .SetProperty(x => x.SentAt, DateTimeOffset.UtcNow.AddMinutes(-2)));
        _db.ChangeTracker.Clear();
        _sender.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ResendOtpAsync("new@example.com", default));
        _db.ChangeTracker.Clear();
        Assert.Equal(1, (await _db.RegistrationOtpChallenges.AsNoTracking().SingleAsync()).FailedAttempts);
        await _db.RegistrationOtpChallenges.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddSeconds(-31)));
        _db.ChangeTracker.Clear();
        _sender.Fail = false;
        await _service.ResendOtpAsync("new@example.com", default);
        _db.ChangeTracker.Clear();
        Assert.Equal(0, (await _db.RegistrationOtpChallenges.AsNoTracking().SingleAsync()).FailedAttempts);
    }

    [Fact]
    public async Task InFlightResendReservationBlocksConcurrentRequest()
    {
        await _service.RegisterAsync(Request(), default);
        _db.ChangeTracker.Clear();
        await _db.RegistrationOtpChallenges.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-2))
            .SetProperty(x => x.SentAt, DateTimeOffset.UtcNow.AddMinutes(-2)));
        _db.ChangeTracker.Clear();
        _sender.Pause = true;
        var first = _service.ResendOtpAsync("new@example.com", default);
        try
        {
            await _sender.Sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await _service.ResendOtpAsync("new@example.com", default);
            Assert.Equal(2, _sender.Count);
        }
        finally
        {
            _sender.Release.TrySetResult();
            await first;
        }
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
        var otherPassword = Request("NEW@example.com");
        otherPassword = new RegisterRequest { Email = otherPassword.Email, Password = "DifferentPassword9!",
            DisplayName = otherPassword.DisplayName, Role = otherPassword.Role, MobileNumber = otherPassword.MobileNumber,
            AcceptTerms = true, AcceptPrivacy = true };
        Assert.Equal(RegistrationResultKind.Conflict, (await _service.RegisterAsync(otherPassword, default)).Kind);
        var admin = new RegisterRequest { Email = "admin@example.com", Password = "ValidPassword123!",
            DisplayName = "Admin", Role = "admin", MobileNumber = "0771234567", AcceptTerms = true, AcceptPrivacy = true };
        Assert.Equal(RegistrationResultKind.InvalidRole, (await _service.RegisterAsync(admin, default)).Kind);
    }

    [Fact]
    public async Task UnverifiedAccountCanRegisterAgainWithSamePassword()
    {
        var first = await _service.RegisterAsync(Request(), default);
        var again = await _service.RegisterAsync(Request("NEW@example.com"), default);
        Assert.Equal(RegistrationResultKind.Created, again.Kind);
        Assert.Equal(first.Response!.UserId, again.Response!.UserId);
        Assert.True(again.Response.VerificationRequired);
    }

    [Theory]
    [InlineData("donor")]
    [InlineData("volunteer")]
    [InlineData("admin")]
    public async Task DonorVolunteerAndAdminRolesAreNotPubliclyRegistrable(string roleCode)
    {
        var request = new RegisterRequest
        {
            Email = $"{roleCode}@example.com",
            Password = "ValidPassword123!",
            DisplayName = "Invalid Public Role",
            Role = roleCode,
            MobileNumber = "0771234567",
            AcceptTerms = true,
            AcceptPrivacy = true
        };

        Assert.Equal(RegistrationResultKind.InvalidRole, (await _service.RegisterAsync(request, default)).Kind);
    }

    [Fact]
    public async Task ProviderOtpActivatesAccountWithoutGrantingProviderRole()
    {
        var request = new RegisterRequest
        {
            Email = "provider@example.com",
            Password = "ValidPassword123!",
            DisplayName = "Provider Applicant",
            Role = "service_provider",
            MobileNumber = "0771234567",
            AcceptTerms = true,
            AcceptPrivacy = true
        };

        var result = await _service.RegisterAsync(request, default);
        Assert.Equal(RegistrationResultKind.Created, result.Kind);

        _db.ChangeTracker.Clear();
        var challenge = await _db.RegistrationOtpChallenges.SingleAsync();
        Assert.NotNull(_sender.Code);
        Assert.NotNull(challenge.SentAt);
        var provider = await _db.Users.SingleAsync(x => x.NormalizedLoginIdentifier == "provider@example.com");
        Assert.True(_otp.VerifyRegistration(provider.UserId, _sender.Code!, challenge.OtpHash));
        Assert.True(await _service.VerifyOtpAsync("provider@example.com", _sender.Code!, default));
        _db.ChangeTracker.Clear();

        var user = await _db.Users.Include(x => x.UserRoles).ThenInclude(x => x.Role)
            .SingleAsync(x => x.NormalizedLoginIdentifier == "provider@example.com");
        Assert.Equal("active", user.AccountStatus);
        Assert.Contains(user.UserRoles, assignment => assignment.Role.RoleCode == "normal_user");
        Assert.DoesNotContain(user.UserRoles, assignment => assignment.Role.RoleCode == "service_provider");

        var providerRole = await _db.Roles.SingleAsync(x => x.RoleCode == "service_provider");
        _db.RoleApplications.Add(new RoleApplication
        {
            ApplicationId = Guid.NewGuid(),
            UserId = user.UserId,
            RoleId = providerRole.RoleId,
            Role = providerRole,
            Reason = "Provider application",
            Status = RoleApplicationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        // The pending applicant can still sign in (to finish NIC upload / see pending status),
        // but receives no provider role until an Admin approves the application.
        var pendingLogin = await new LoginService(_db, _passwords)
            .LoginAsync(new LoginRequest
            {
                Email = "provider@example.com",
                Password = "ValidPassword123!"
            }, default);
        Assert.Equal(LoginResultKind.Authenticated, pendingLogin.Kind);
        Assert.DoesNotContain(pendingLogin.Roles!, role => role.RoleCode == "service_provider");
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
            .SetProperty(x => x.SentAt, DateTimeOffset.UtcNow.AddMinutes(-2))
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
        user.UserRoles.Add(new UserRole { User = user, RoleId = _db.Roles.Single(x => x.RoleCode == "normal_user").RoleId });
        _db.Users.Add(user); await _db.SaveChangesAsync(); _db.ChangeTracker.Clear();
        Assert.Equal(LoginResultKind.Authenticated, (await new LoginService(_db, _passwords)
            .LoginAsync(new LoginRequest { Email = "old@example.com", Password = "ValidPassword123!" }, default)).Kind);
    }

    [Fact]
    public async Task ProviderRegistrationCreatesOnePendingApplicationForAdminReview()
    {
        RegisterRequest Provider() => new()
        {
            Email = "provider@example.com", Password = "ValidPassword123!", DisplayName = "Provider",
            Role = "normal_user", MobileNumber = "0771234567", AcceptTerms = true, AcceptPrivacy = true,
            ProviderSpecialization = "electrical", ProviderExperienceYears = 3,
            ProviderServiceArea = "Colombo", ProviderDescription = "Electrical repairs"
        };
        Assert.Equal(RegistrationResultKind.Created, (await _service.RegisterAsync(Provider(), default)).Kind);
        // Re-submitting the still-unverified registration must not duplicate the application.
        Assert.Equal(RegistrationResultKind.Created, (await _service.RegisterAsync(Provider(), default)).Kind);
        _db.ChangeTracker.Clear();
        var application = await _db.RoleApplications.Include(x => x.Role).SingleAsync();
        Assert.Equal("service_provider", application.Role.RoleCode);
        Assert.Equal(RoleApplicationStatus.Pending, application.Status);
        Assert.Equal("electrical", application.Specialization);
        Assert.Equal(3, application.ExperienceYears);
        Assert.Equal("Colombo", application.ServiceArea);
        Assert.Equal("Electrical repairs", application.ProfessionalDescription);
    }

    [Fact]
    public async Task CustomerRegistrationCreatesNoApplication()
    {
        await _service.RegisterAsync(Request(), default);
        Assert.False(await _db.RoleApplications.AnyAsync());
    }

    private sealed class FakeSender : IEmailSender
    {
        public string? Code { get; private set; }
        public bool Fail { get; set; }
        public bool Pause { get; set; }
        public TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count { get; private set; }
        public async Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        {
            Count++;
            if (Fail) throw new InvalidOperationException("Simulated delivery failure");
            Code = System.Text.RegularExpressions.Regex.Match(messageBody, "[0-9]{6}").Value;
            if (Pause)
            {
                Sending.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }
}
