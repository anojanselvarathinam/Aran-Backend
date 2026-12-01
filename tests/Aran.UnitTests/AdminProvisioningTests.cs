using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed class AdminProvisioningTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly PasswordHashingService _passwords = new();
    private readonly AuditLogService _audit;
    private readonly Guid _adminRoleId = Guid.NewGuid();

    public AdminProvisioningTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        _db.Roles.Add(new Role { RoleId = _adminRoleId, RoleCode = "admin", Scope = "shared" });
        _db.SaveChanges();
        _audit = new AuditLogService(_db, TimeProvider.System);
    }

    [Fact]
    public async Task CreatesTwoDistinctHashedAccountsAndRejectsThird()
    {
        Assert.Equal(AdminProvisioningResult.Created, await Provision("admin1@example.test", "SecurePassword-111"));
        Assert.Equal(AdminProvisioningResult.Created, await Provision("admin2@example.test", "SecurePassword-222"));

        var accounts = await _db.Users.Include(x => x.Credential).Include(x => x.Profile)
            .Include(x => x.UserRoles).ToArrayAsync();
        Assert.Equal(2, accounts.Length);
        Assert.All(accounts, user =>
        {
            Assert.Equal("active", user.AccountStatus);
            Assert.NotNull(user.Profile);
            Assert.NotEqual("SecurePassword-111", user.Credential!.PasswordHash);
            Assert.True(_passwords.VerifyPassword(user.NormalizedLoginIdentifier.StartsWith("admin1", StringComparison.Ordinal)
                ? "SecurePassword-111" : "SecurePassword-222", user.Credential.PasswordHash));
            Assert.Contains(user.UserRoles, role => role.RoleId == _adminRoleId);
        });
        var login = new LoginService(_db, _passwords);
        Assert.Equal(LoginResultKind.Authenticated,
            (await login.LoginAsync(new LoginRequest { Email = "admin1@example.test", Password = "SecurePassword-111" }, default)).Kind);
        Assert.Equal(LoginResultKind.Authenticated,
            (await login.LoginAsync(new LoginRequest { Email = "admin2@example.test", Password = "SecurePassword-222" }, default)).Kind);
        Assert.Equal(LoginResultKind.AuthenticationFailed,
            (await login.LoginAsync(new LoginRequest { Email = "admin1@example.test", Password = "wrong-password" }, default)).Kind);
        Assert.Equal(AdminProvisioningResult.MaximumReached, await Provision("admin3@example.test", "SecurePassword-333"));
        Assert.Equal(AdminProvisioningService.MaximumReachedMessage,
            AdminProvisioningService.MaximumReachedMessage);
        Assert.Equal(2, await _db.AuditLogs.CountAsync());
        Assert.DoesNotContain("Password", string.Join(" ", await _db.AuditLogs.Select(x => x.NewValues).ToArrayAsync()),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InactiveAdminCountsAndDuplicateNormalUserIsNotPromoted()
    {
        Assert.Equal(AdminProvisioningResult.Created, await Provision("admin1@example.test", "SecurePassword-111"));
        var first = await _db.Users.SingleAsync(x => x.NormalizedLoginIdentifier == "admin1@example.test");
        first.AccountStatus = "inactive";
        await _db.SaveChangesAsync();
        Assert.Equal(AdminProvisioningResult.Created, await Provision("admin2@example.test", "SecurePassword-222"));
        Assert.Equal(AdminProvisioningResult.MaximumReached, await Provision("admin3@example.test", "SecurePassword-333"));

        var normalRole = new Role { RoleId = Guid.NewGuid(), RoleCode = "normal_user", Scope = "shared" };
        var existing = new User { UserId = Guid.NewGuid(), LoginIdentifier = "person@example.test",
            NormalizedLoginIdentifier = "person@example.test", AccountStatus = "active" };
        existing.UserRoles.Add(new UserRole { User = existing, Role = normalRole, RoleId = normalRole.RoleId });
        _db.AddRange(normalRole, existing);
        await _db.SaveChangesAsync();
        Assert.Equal(AdminProvisioningResult.DuplicateEmail,
            await Provision("person@example.test", "SecurePassword-444"));
        Assert.Single(await _db.UserRoles.Where(x => x.UserId == existing.UserId).ToArrayAsync());
    }

    [Theory]
    [InlineData("not-an-email", "SecurePassword-111", "Admin")]
    [InlineData("admin@example.test", "short", "Admin")]
    [InlineData("admin@example.test", "SecurePassword-111", " ")]
    public async Task InvalidAdminInputsAreRejectedWithoutWrites(string email, string password, string name)
    {
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(
            () => Provision(email, password, name));
        Assert.Empty(await _db.Users.ToArrayAsync());
        Assert.Empty(await _db.AuditLogs.ToArrayAsync());
    }

    [Fact]
    public void PasswordConfirmationMismatchIsRejectedWithoutEchoingValues()
    {
        var error = Assert.Throws<System.ComponentModel.DataAnnotations.ValidationException>(
            () => AdminProvisioningService.ValidatePasswordConfirmation("Secret-Password-111", "Secret-Password-222"));
        Assert.Equal("Password confirmation did not match.", error.Message);
        Assert.DoesNotContain("Secret-Password", error.Message, StringComparison.Ordinal);
    }

    private Task<AdminProvisioningResult> Provision(string email, string password, string name = "Test Admin")
        => new AdminProvisioningService(_db, _passwords, _audit, TimeProvider.System)
            .CreateAsync(name, email, password);

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
