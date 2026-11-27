using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace Aran.UnitTests;

public sealed class SqliteAuthenticationCompatibilityTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly ITestOutputHelper _output;

    public SqliteAuthenticationCompatibilityTests(ITestOutputHelper output)
    {
        _output = output;
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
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
    [InlineData("users", "login_identifier", "users_login_not_empty")]
    [InlineData("users", "normalized_login_identifier", "users_normalized_login_not_empty")]
    [InlineData("user_credentials", "password_hash", "credentials_password_hash_not_empty")]
    [InlineData("user_profiles", "display_name", "user_profiles_name_not_empty")]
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

        // PostgreSQL trim, like the earlier btrim constraint, preserves tabs and newlines.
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

    [Theory]
    [InlineData("roles")]
    [InlineData("users")]
    public void RawPostgreSqlChecksReproduceParserFailureButTranslationRetainsConstraints(string table)
    {
        var script = _db.Database.GenerateCreateScript();
        var sql = Regex.Match(script, $"CREATE TABLE \"{table}\" [\\s\\S]*?;").Value;
        Assert.NotEmpty(sql);
        _output.WriteLine(sql); // Schema only: never log row contents or configuration.
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var failure = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Equal(1, failure.SqliteErrorCode);
        Assert.Contains(table == "roles" ? "unrecognized token: \":\"" : "syntax error", failure.Message);
        command.CommandText = SqliteTestCompatibility.TranslateSchemaCommand(sql);
        Assert.DoesNotContain("::text", command.CommandText);
        Assert.DoesNotContain("ANY (ARRAY", command.CommandText);
        command.ExecuteNonQuery();
        Assert.Contains(table == "roles" ? "roles_valid_role_scope" : "users_valid_account_status", command.CommandText);
        // Translation is execution-only: the EF model still generates PostgreSQL checks.
        Assert.Equal(script, _db.Database.GenerateCreateScript());
    }

    [Fact]
    public void TranslationDoesNotTouchQueriesOtherTablesOrUnrecognizedExpressions()
    {
        foreach (var sql in new[]
        {
            "SELECT 'admin'::text", "UPDATE users SET account_status = 'active'::text",
            "CREATE TABLE \"other\" (value text CHECK (value = 'active'::text));",
            "CREATE TABLE \"roles\" (value text, CONSTRAINT \"roles_valid_role_scope\" CHECK (value = 'new'::text));"
        }) Assert.Equal(sql, SqliteTestCompatibility.TranslateSchemaCommand(sql));
    }

    [Fact]
    public async Task AsyncEnsureCreatedUsesSameCompatibilityAndKeepsOtpChecks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        SqliteTestCompatibility.Register(connection);
        await using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        Assert.True(await db.Database.EnsureCreatedAsync());
        Assert.False(await db.Database.EnsureCreatedAsync());
        Assert.Empty(await db.EmailOtpChallenges.ToListAsync());
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE name = 'email_otp_challenges'";
        var sql = Assert.IsType<string>(await command.ExecuteScalarAsync());
        Assert.Contains("octet_length(otp_hash) = 32", sql);
        Assert.Contains("failed_attempts BETWEEN 0 AND 5", sql);
    }

    [Fact]
    public void AllRoleScopePairsRetainTheirExactAllowlist()
    {
        var allowed = new Dictionary<string, string>
        {
            ["admin"] = "shared", ["normal_user"] = "shared", ["service_provider"] = "nearfix",
            ["donor"] = "rescuelink", ["volunteer"] = "rescuelink"
        };
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE roles SET role_code=$role, scope=$scope";
        var role = command.Parameters.AddWithValue("$role", "");
        var scope = command.Parameters.AddWithValue("$scope", "");
        foreach (var candidate in allowed.Keys.Concat(new[] { "unknown", "ADMIN", "" }))
        foreach (var candidateScope in new[] { "shared", "nearfix", "rescuelink", "SHARED", "" })
        {
            role.Value = candidate;
            scope.Value = candidateScope;
            if (allowed.TryGetValue(candidate, out var expected) && expected == candidateScope)
                Assert.Equal(1, command.ExecuteNonQuery());
            else AssertCheckFailure(() => command.ExecuteNonQuery(), "roles_valid_role_scope");
        }
    }

    [Fact]
    public void AccountStatusRetainsItsExactAllowlistAndNullability()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE users SET account_status=$status";
        var status = command.Parameters.AddWithValue("$status", "");
        foreach (var value in new[] { "pending", "active", "inactive", "suspended" })
        {
            status.Value = value;
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        foreach (var value in new[] { "unknown", "ACTIVE", " active", "" })
        {
            status.Value = value;
            AssertCheckFailure(() => command.ExecuteNonQuery(), "users_valid_account_status");
        }
        status.Value = DBNull.Value;
        Assert.Equal(1299, Assert.Throws<SqliteException>(() => command.ExecuteNonQuery()).SqliteExtendedErrorCode);
    }

    [Fact]
    public void IncomingProfileLengthConstraintRemainsEnforced()
    {
        _db.Database.ExecuteSqlInterpolated($"UPDATE user_profiles SET display_name={new string('a', 100)}");
        AssertCheckFailure(() => _db.Database.ExecuteSqlInterpolated(
            $"UPDATE user_profiles SET display_name={new string('a', 101)}"), "user_profiles_name_length");
    }

    [Theory]
    [InlineData("otp_hash = zeroblob(0)", "otp_hash_length")]
    [InlineData("otp_hash = zeroblob(31)", "otp_hash_length")]
    [InlineData("otp_hash = zeroblob(33)", "otp_hash_length")]
    [InlineData("failed_attempts = -1", "failed_attempts_range")]
    [InlineData("failed_attempts = 6", "failed_attempts_range")]
    [InlineData("expires_at = created_at", "expiry_after_creation")]
    [InlineData("expires_at = datetime(created_at, '-1 second')", "expiry_after_creation")]
    [InlineData("sent_at = datetime(created_at, '-1 second')", "sent_at_after_creation")]
    [InlineData("consumed_at = datetime(created_at, '-1 second')", "consumed_at_after_creation")]
    public void OtpSecurityChecksRejectInvalidRows(string assignment, string constraintSuffix)
    {
        SeedOtp();
        // SQL fragments are fixed test cases, not external input.
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE email_otp_challenges SET " + assignment;
        AssertCheckFailure(() => command.ExecuteNonQuery(),
            "ck_email_otp_challenges_" + constraintSuffix);
    }

    [Fact]
    public void OtpBinaryLengthValidBoundariesAndRecipientRelationshipRemainEnforced()
    {
        var challenge = SeedOtp();
        _db.ChangeTracker.Clear();
        var stored = _db.EmailOtpChallenges.Single();
        Assert.Equal(challenge.OtpHash, stored.OtpHash);
        Assert.Equal(32, stored.OtpHash.Length);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.SentAt);
        Assert.Null(stored.ConsumedAt);
        Assert.Equal(TimeSpan.Zero, stored.CreatedAt.Offset);
        _db.Database.ExecuteSqlRaw("UPDATE email_otp_challenges SET failed_attempts=5, sent_at=created_at, consumed_at=created_at");
        Assert.Equal(1299, Assert.Throws<SqliteException>(() => _db.Database.ExecuteSqlRaw(
            "UPDATE email_otp_challenges SET otp_hash=NULL")).SqliteExtendedErrorCode);
        Assert.Equal(787, Assert.Throws<SqliteException>(() => _db.Database.ExecuteSqlInterpolated(
            $"UPDATE email_otp_challenges SET user_id={Guid.NewGuid()}")).SqliteExtendedErrorCode);
        _db.Database.ExecuteSqlRaw("DELETE FROM users");
        Assert.Empty(_db.EmailOtpChallenges.AsNoTracking().ToList());
    }

    private EmailOtpChallenge SeedOtp()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var challenge = new EmailOtpChallenge
        {
            UserId = _db.Users.Single().UserId, OtpHash = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray(),
            CreatedAt = now, ExpiresAt = now.AddMinutes(5)
        };
        _db.EmailOtpChallenges.Add(challenge);
        _db.SaveChanges();
        return challenge;
    }

    private static void AssertCheckFailure(Action action, string constraint)
    {
        var error = Assert.Throws<SqliteException>(action);
        Assert.Equal(275, error.SqliteExtendedErrorCode);
        Assert.Contains(constraint, error.Message);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
