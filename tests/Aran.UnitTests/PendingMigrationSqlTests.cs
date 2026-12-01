using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aran.UnitTests;

// SQL generation only; these tests do not execute PostgreSQL DDL or triggers.
[Trait("Category", "OfflineMigration")]
public sealed class PendingMigrationSqlTests
{
    private const string Previous = "20261128200713_AddNearFixBookings";
    private const string Target = "20261201114749_AddAdminRefreshRotation";

    [Fact]
    public void PendingScriptHasExpectedOrderAndNullCommissionSeed()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var script = db.GetService<IMigrator>().GenerateScript(Previous, Target);
        var expected = new[]
        {
            "20261129231339_AddNearFixJobs", "20261130032354_IntegrateNearFixJobs",
            "20261130044431_CompleteNearFixJobs", "20261130065054_ResolveNearFixDisputes",
            "20261130110303_AddNearFixPayments", "20261130115329_EnableNearFixPaymentRetries",
            "20261130122300_AddNearFixRatings", "20261130122424_AddNearFixRatingParticipantKeys",
            "20261130125321_AddNearFixComplaints", "20261130175147_AddNearFixServiceLabourPricing",
            "20261201000100_EnforceMaximumTwoAdminAccounts",
            "20261201113724_AddPersistedAdminSessions", Target
        };
        var positions = expected.Select(id => script.IndexOf($"VALUES ('{id}'", StringComparison.Ordinal)).ToArray();
        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.True(positions.SequenceEqual(positions.Order()));
        Assert.Equal(13, script.Split("START TRANSACTION;", StringSplitOptions.None).Length - 1);
        Assert.Contains("TIMESTAMPTZ '1970-01-01T00:00:00Z', NULL)", script);
        Assert.DoesNotContain("TIMESTAMPTZ '1970-01-01T00:00:00Z', '')", script);
    }

    [Fact]
    public void AdminMigrationsValidateRoleAndSecureBothTables()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var script = db.GetService<IMigrator>().GenerateScript(
            "20261130175147_AddNearFixServiceLabourPricing", Target);
        Assert.Contains("LOCK TABLE public.user_roles IN SHARE ROW EXCLUSIVE MODE", script);
        Assert.Contains("Expected exactly one shared Admin role", script);
        Assert.Contains("Existing Admin account count", script);
        Assert.Contains("FOR UPDATE", script);
        Assert.Contains("CREATE TRIGGER trg_user_roles_maximum_two_admins", script);
        foreach (var table in new[] { "admin_sessions", "admin_session_refresh_tokens" })
        {
            Assert.Contains($"ALTER TABLE public.{table} ENABLE ROW LEVEL SECURITY", script);
            Assert.Contains($"REVOKE ALL PRIVILEGES ON TABLE public.{table} FROM PUBLIC", script);
            Assert.Contains($"to_regclass('public.{table}')", script);
            Assert.DoesNotContain($"CREATE POLICY", script);
        }
    }
}
