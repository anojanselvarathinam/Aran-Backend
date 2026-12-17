using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Aran.Api.Services.ExternalLogin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aran.UnitTests;

public sealed class ExternalLoginTests : IDisposable
{
    private readonly SqliteConnection _connection = new($"Data Source=ExternalLogin-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=15");
    private readonly AranDbContext _db;
    private readonly TestClock _clock = new();
    private readonly FakeVerifier _google = new("google");
    private readonly FakeVerifier _facebook = new("facebook");
    private readonly ExternalLoginService _service;
    private readonly PasswordHashingService _passwords = new();
    private readonly Role _normal = new() { RoleCode = "normal_user", Scope = "shared" };
    private readonly Role _admin = new() { RoleCode = "admin", Scope = "shared" };

    public ExternalLoginTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        _db.Roles.AddRange(_normal, _admin);
        _db.SaveChanges();
        var key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(x => (byte)x).ToArray());
        var jwt = new JwtTokenService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests", ["Jwt:SigningKey"] = key }).Build(), _clock);
        _service = new(_db, [_google, _facebook], new MobileSessionService(_db, jwt, _clock), _clock);
    }

    private Guid SeedUser(string email, bool withPassword, Role role, string status = "active")
    {
        var user = new User { UserId = Guid.NewGuid(), LoginIdentifier = email, NormalizedLoginIdentifier = email, AccountStatus = status };
        if (withPassword) user.Credential = new() { PasswordHash = _passwords.HashPassword("Password123!"), User = user };
        user.UserRoles.Add(new() { User = user, RoleId = role.RoleId });
        _db.Users.Add(user); _db.SaveChanges(); _db.ChangeTracker.Clear();
        return user.UserId;
    }

    [Fact]
    public async Task NewGoogleUserGetsActiveNormalUserAccountAndTokens()
    {
        _google.Identity = new("google", "g-1", "New.Person@Gmail.com", true, "New Person");

        var result = await _service.LoginAsync("google", "token", default);

        Assert.Equal(ExternalLoginOutcome.Authenticated, result.Outcome);
        Assert.Equal(["normal_user"], result.Response!.Roles);
        Assert.StartsWith("mobile.", result.Response.RefreshToken);
        var user = await _db.Users.Include(x => x.Profile).Include(x => x.Credential).SingleAsync();
        Assert.Equal("new.person@gmail.com", user.NormalizedLoginIdentifier);
        Assert.Equal("active", user.AccountStatus);
        Assert.Equal("New Person", user.Profile!.DisplayName);
        Assert.Null(user.Credential); // no password: password login stays impossible
        var link = await _db.UserExternalLogins.SingleAsync();
        Assert.Equal(("google", "g-1", user.UserId), (link.Provider, link.ProviderUserId, link.UserId));
    }

    [Fact]
    public async Task SecondGoogleLoginReusesTheSameAccount()
    {
        _google.Identity = new("google", "g-1", "a@gmail.com", true, "A");
        var first = await _service.LoginAsync("google", "token", default);
        _google.Identity = _google.Identity with { Email = "changed@gmail.com" };
        var second = await _service.LoginAsync("Google", "token", default);

        Assert.Equal(first.Response!.UserId, second.Response!.UserId);
        Assert.Equal(1, await _db.Users.CountAsync());
    }

    [Fact]
    public async Task GoogleDoesNotLinkToExistingAccountByMatchingEmailAlone()
    {
        SeedUser("member@gmail.com", withPassword: true, _normal);
        _google.Identity = new("google", "g-2", "member@gmail.com", true, "Member");

        var result = await _service.LoginAsync("google", "token", default);

        Assert.Equal(ExternalLoginOutcome.UsePasswordLogin, result.Outcome);
        Assert.Null(result.Response);
        Assert.Empty(await _db.UserExternalLogins.ToListAsync());
        Assert.Equal(1, await _db.Users.CountAsync());
        var roles = await _db.UserRoles.Include(x => x.Role).Select(x => x.Role!.RoleCode).ToListAsync();
        Assert.Equal(["normal_user"], roles);
    }

    [Fact]
    public async Task GoogleDoesNotTakeOverAnAccountCreatedWithFacebook()
    {
        _facebook.Identity = new("facebook", "fb-9", "same@gmail.com", true, "Same");
        var facebook = await _service.LoginAsync("facebook", "token", default);
        _google.Identity = new("google", "g-9", "same@gmail.com", true, "Same");

        var google = await _service.LoginAsync("google", "token", default);

        Assert.Equal(ExternalLoginOutcome.Authenticated, facebook.Outcome);
        Assert.Equal(ExternalLoginOutcome.UsePasswordLogin, google.Outcome);
        Assert.Equal(1, await _db.Users.CountAsync());
        Assert.Equal("facebook", (await _db.UserExternalLogins.SingleAsync()).Provider);
    }

    [Fact]
    public async Task FacebookDoesNotTakeOverAPasswordAccount()
    {
        SeedUser("member@example.com", withPassword: true, _normal);
        _facebook.Identity = new("facebook", "fb-1", "member@example.com", true, "Member");

        var result = await _service.LoginAsync("facebook", "token", default);

        Assert.Equal(ExternalLoginOutcome.UsePasswordLogin, result.Outcome);
        Assert.Empty(await _db.UserExternalLogins.ToListAsync());
    }

    [Fact]
    public async Task NewFacebookUserIsCreated()
    {
        _facebook.Identity = new("facebook", "fb-9", "fb@example.com", true, "FB User");
        var result = await _service.LoginAsync("facebook", "token", default);
        Assert.Equal(ExternalLoginOutcome.Authenticated, result.Outcome);
        Assert.Equal(["normal_user"], result.Response!.Roles);
    }

    [Fact]
    public async Task FacebookUserWithoutEmailIsCreatedAndSignsInAgainToTheSameAccount()
    {
        _facebook.Identity = new("facebook", "fb-phone-1", null, false, "Phone Only");

        var first = await _service.LoginAsync("facebook", "token", default);

        Assert.Equal(ExternalLoginOutcome.Authenticated, first.Outcome);
        Assert.Equal(["normal_user"], first.Response!.Roles);
        var user = await _db.Users.Include(x => x.Profile).SingleAsync();
        Assert.Equal("facebook-fb-phone-1@facebook.invalid", user.LoginIdentifier);
        Assert.Equal("facebook-fb-phone-1@facebook.invalid", user.NormalizedLoginIdentifier);
        Assert.Equal("Phone Only", user.Profile!.DisplayName);
        Assert.Null(await _db.UserCredentials.SingleOrDefaultAsync(x => x.UserId == user.UserId));
        var link = await _db.UserExternalLogins.SingleAsync();
        Assert.Equal(("facebook", "fb-phone-1", (string?)null), (link.Provider, link.ProviderUserId, link.Email));

        _db.ChangeTracker.Clear();
        var second = await _service.LoginAsync("facebook", "token", default);
        Assert.Equal(ExternalLoginOutcome.Authenticated, second.Outcome);
        Assert.Equal(1, await _db.Users.CountAsync());
        Assert.Equal(1, await _db.UserExternalLogins.CountAsync());
    }

    [Fact]
    public async Task FacebookUserWithoutEmailOrNameGetsAGenericDisplayName()
    {
        _facebook.Identity = new("facebook", "fb-phone-2", "  ", false, null);
        Assert.Equal(ExternalLoginOutcome.Authenticated, (await _service.LoginAsync("facebook", "token", default)).Outcome);
        Assert.Equal("Facebook user", (await _db.UserProfiles.SingleAsync()).DisplayName);
    }

    [Theory]
    [InlineData(null, true, ExternalLoginOutcome.EmailRequired)]
    [InlineData("x@gmail.com", false, ExternalLoginOutcome.EmailNotVerified)]
    public async Task NewAccountNeedsAVerifiedEmail(string? email, bool verified, ExternalLoginOutcome expected)
    {
        _google.Identity = new("google", "g-3", email, verified, null);
        Assert.Equal(expected, (await _service.LoginAsync("google", "token", default)).Outcome);
        Assert.Equal(0, await _db.Users.CountAsync());
    }

    [Fact]
    public async Task AdminAccountCannotSignInWithGoogle()
    {
        SeedUser("admin@gmail.com", withPassword: true, _admin);
        _google.Identity = new("google", "g-4", "admin@gmail.com", true, "Admin");
        Assert.Equal(ExternalLoginOutcome.AccountNotEligible, (await _service.LoginAsync("google", "token", default)).Outcome);
        Assert.Empty(await _db.UserExternalLogins.ToListAsync());
    }

    [Fact]
    public async Task PendingAccountIsNotLinked()
    {
        SeedUser("pending@gmail.com", withPassword: true, _normal, status: "pending");
        _google.Identity = new("google", "g-5", "pending@gmail.com", true, "P");
        Assert.Equal(ExternalLoginOutcome.AccountNotEligible, (await _service.LoginAsync("google", "token", default)).Outcome);
    }

    [Fact]
    public async Task InvalidUnsupportedAndUnconfiguredAreRejected()
    {
        _google.Identity = null;
        Assert.Equal(ExternalLoginOutcome.InvalidToken, (await _service.LoginAsync("google", "bad", default)).Outcome);
        Assert.Equal(ExternalLoginOutcome.InvalidToken, (await _service.LoginAsync("google", " ", default)).Outcome);
        Assert.Equal(ExternalLoginOutcome.UnsupportedProvider, (await _service.LoginAsync("apple", "t", default)).Outcome);
        _google.NotConfigured = true;
        Assert.Equal(ExternalLoginOutcome.NotConfigured, (await _service.LoginAsync("google", "t", default)).Outcome);
    }

    [Fact]
    public async Task ControllerMapsOutcomesToHttpResponses()
    {
        var controller = new ExternalLoginController(_service, NullLogger<ExternalLoginController>.Instance);
        _google.Identity = new("google", "g-6", "ok@gmail.com", true, "Ok");
        Assert.IsType<OkObjectResult>((await controller.Login(new() { Provider = "google", Token = "t" }, default)).Result);

        _google.Identity = null;
        Assert.IsType<UnauthorizedObjectResult>((await controller.Login(new() { Provider = "google", Token = "t" }, default)).Result);

        SeedUser("taken@example.com", withPassword: true, _normal);
        _facebook.Identity = new("facebook", "fb-2", "taken@example.com", true, "T");
        Assert.IsType<ConflictObjectResult>((await controller.Login(new() { Provider = "facebook", Token = "t" }, default)).Result);

        _google.NotConfigured = true;
        var unavailable = Assert.IsType<ObjectResult>((await controller.Login(new() { Provider = "google", Token = "t" }, default)).Result);
        Assert.Equal(503, unavailable.StatusCode);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class FakeVerifier(string provider) : IExternalIdentityVerifier
    {
        public ExternalIdentity? Identity;
        public bool NotConfigured;
        public string Provider => provider;

        public Task<ExternalIdentity?> VerifyAsync(string token, CancellationToken ct) =>
            NotConfigured ? throw new ExternalLoginNotConfiguredException(provider) : Task.FromResult(Identity);
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;
    }
}
