using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aran.UnitTests;

[Trait("Category", "OfflineMigration")]
public sealed class AuthenticationCompletionMigrationTests
{
    private const string Migration = "20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications";

    [Fact]
    public void ModelAndMigrationAgreeWithoutDatabaseAccess()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        GuestPendingSchemaAssertions.AssertSnapshotMatches(db);
        Assert.Equal(42, db.Database.GetMigrations().Count());
        Assert.Equal("20261210142614_NearFixBookingTimersAndCancellationRequests", db.Database.GetMigrations().Last());
    }

    [Fact]
    public void CorrectiveMigrationSecuresAllSensitiveTablesAndPreservesExistingRows()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript("20261201213143_AddRegistrationVerification", Migration);
        foreach (var table in new[] { "registration_otp_challenges", "password_recovery_challenges", "password_reset_tokens", "mobile_sessions", "mobile_refresh_tokens" })
        {
            Assert.Contains($"ALTER TABLE public.{table} ENABLE ROW LEVEL SECURITY", sql);
            Assert.Contains($"REVOKE ALL PRIVILEGES ON TABLE public.{table} FROM PUBLIC", sql);
            Assert.Contains($"to_regclass('public.{table}')", sql);
        }
        Assert.Contains("relowner = 'postgres'::regrole", sql);
        Assert.Contains("'anon', 'authenticated', 'service_role', 'authenticator'", sql);
        Assert.Contains("pg_has_role(client_role.oid, reachable.oid, 'SET')", sql);
        Assert.Contains("has_any_column_privilege", sql);
        Assert.Contains("MAINTAIN", sql);
        Assert.Contains("Backend lacks", sql);
        Assert.Contains("pg_policy", sql);
        Assert.DoesNotContain("CREATE POLICY", sql);
        Assert.DoesNotContain("DROP TABLE", sql);
        Assert.DoesNotContain("DELETE FROM", sql);
        Assert.DoesNotContain("DROP COLUMN", sql);
        Assert.Contains("trg_provider_application_details", sql);
        Assert.Equal(1, sql.Split("START TRANSACTION;").Length - 1);
        Assert.Equal(1, sql.Split("COMMIT;").Length - 1);
    }
}
