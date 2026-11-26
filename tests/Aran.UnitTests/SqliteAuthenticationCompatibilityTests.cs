using Aran.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed class SqliteAuthenticationCompatibilityTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;

    public SqliteAuthenticationCompatibilityTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.Database.ExecuteSqlRaw("""
            INSERT INTO users (login_identifier, normalized_login_identifier) VALUES ('test-user', 'TEST-USER');
            INSERT INTO roles (role_code, scope) VALUES ('normal_user', 'shared');
            INSERT INTO user_credentials (user_id, password_hash) SELECT user_id, 'test-only-hash' FROM users;
            INSERT INTO user_profiles (user_id, display_name) SELECT user_id, 'Test User' FROM users;
            INSERT INTO user_roles (user_id, role_id) SELECT user_id, role_id FROM users CROSS JOIN roles;
            """);
    }

    [Theory]
    [InlineData("users", "login_identifier", "ck_users_login_identifier_non_empty")]
    [InlineData("users", "normalized_login_identifier", "ck_users_normalized_login_identifier_non_empty")]
    [InlineData("user_credentials", "password_hash", "ck_user_credentials_password_hash_non_empty")]
    [InlineData("user_profiles", "display_name", "ck_user_profiles_display_name_non_empty")]
    public void AuthenticationNonEmptyConstraintsRemainEnforced(string table, string column, string constraint)
    {
        using var command = _connection.CreateCommand();
        // Identifiers come only from the fixed InlineData above.
        command.CommandText = $"UPDATE {table} SET {column} = $value";
        var value = command.Parameters.AddWithValue("$value", "");
        foreach (var invalid in new[] { "", "   " })
        {
            value.Value = invalid;
            var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
            Assert.Equal(275, error.SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_CHECK
            Assert.Contains(constraint, error.Message);
        }

        // One-argument PostgreSQL btrim preserves tabs and newlines.
        value.Value = " \t\n ";
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    [Fact]
    public void AuthenticationDefaultsProduceReadableIdsAndUtcTimestamps()
    {
        var user = _db.Users.Include(user => user.Credential).Include(user => user.Profile)
            .Include(user => user.UserRoles).ThenInclude(userRole => userRole.Role).Single();
        Assert.NotEqual(Guid.Empty, user.UserId);
        Assert.Equal("active", user.AccountStatus);
        var userRole = Assert.Single(user.UserRoles);
        Assert.NotEqual(Guid.Empty, userRole.RoleId);
        Assert.NotEqual(user.UserId, userRole.RoleId);
        Assert.Equal("normal_user", userRole.Role.RoleCode);
        foreach (var timestamp in new[] { user.CreatedAt, user.UpdatedAt, user.Credential!.CreatedAt,
                     user.Profile!.CreatedAt, user.Profile.UpdatedAt, userRole.AssignedAt })
        {
            Assert.InRange(timestamp, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
            Assert.Equal(TimeSpan.Zero, timestamp.Offset);
        }
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
