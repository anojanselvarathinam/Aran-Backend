using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

[Trait("Category", "OfflineMigration")]
public sealed class GuestAndProviderIdentityMigrationTests
{
    private const string Previous = "20261202163506_RescueLinkDisasterRelief";
    private const string Current = "20261202164325_AddGuestAndProviderIdentityPersistence";

    [Fact]
    public void RescueLinkMigrationDesignerMatchesItsHistoricalBaseAndAdditiveOperations()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var assembly = db.GetService<IMigrationsAssembly>();
        const string beforeId = "20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications";
        const string rescueId = "20261202163506_RescueLinkDisasterRelief";
        var beforeMigration = assembly.CreateMigration(assembly.Migrations[beforeId], db.Database.ProviderName!);
        var migration = assembly.CreateMigration(assembly.Migrations[rescueId], db.Database.ProviderName!);
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var before = initializer.Initialize(beforeMigration.TargetModel, designTime: true);
        var after = initializer.Initialize(migration.TargetModel, designTime: true);
        var differ = db.GetService<IMigrationsModelDiffer>();
        var expected = differ.GetDifferences(before.GetRelationalModel(), after.GetRelationalModel());
        var actual = migration.UpOperations.Where(x => x is not SqlOperation).ToArray();

        Assert.Equal(new[] { "Disasters", "EvacuationGuidance", "PreparednessGuidance", "ReliefRequestItems",
                "ReliefRequestStatusHistory", "ReliefRequests", "Shelters" },
            expected.OfType<CreateTableOperation>().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(expected, x => Assert.True(x is CreateTableOperation or CreateIndexOperation));
        Assert.Equal(expected.Select(DescribeOperation).OrderBy(x => x, StringComparer.Ordinal),
            actual.Select(DescribeOperation).OrderBy(x => x, StringComparer.Ordinal));
    }

    private static string DescribeOperation(MigrationOperation operation) => operation switch
    {
        CreateTableOperation table => string.Join("|", new[]
        {
            "TABLE", table.Schema ?? "public", table.Name,
            string.Join(";", table.Columns.Select(column => string.Join(":", column.Name, column.ColumnType,
                column.IsNullable, column.MaxLength, column.Precision, column.Scale, column.DefaultValueSql,
                column.ComputedColumnSql)).OrderBy(x => x, StringComparer.Ordinal)),
            table.PrimaryKey is null ? "" : $"PK:{table.PrimaryKey.Name}:{string.Join(",", table.PrimaryKey.Columns)}",
            string.Join(";", table.ForeignKeys.Select(fk => $"FK:{fk.Name}:{fk.PrincipalSchema}:{fk.PrincipalTable}:" +
                $"{string.Join(",", fk.Columns)}:{string.Join(",", fk.PrincipalColumns ?? Array.Empty<string>())}:{fk.OnDelete}")
                .OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(";", table.CheckConstraints.Select(check => $"CK:{check.Name}:{check.Sql}")
                .OrderBy(x => x, StringComparer.Ordinal))
        }),
        CreateIndexOperation index => $"INDEX|{index.Schema ?? "public"}|{index.Table}|{index.Name}|" +
            $"{string.Join(",", index.Columns)}|{index.IsUnique}|{index.Filter}",
        _ => throw new InvalidOperationException($"Unexpected migration operation type {operation.GetType().Name}.")
    };

    [Fact]
    public void MigrationAndDesignerMatchOnlyTheExpectedAdditiveModelChanges()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[Current], db.Database.ProviderName!);
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var before = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel, designTime: true);
        var after = initializer.Initialize(migration.TargetModel, designTime: true);
        var differ = db.GetService<IMigrationsModelDiffer>();
        var expected = differ.GetDifferences(before.GetRelationalModel(), after.GetRelationalModel());
        var actual = migration.UpOperations.Where(x => x is not SqlOperation).ToArray();
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(expected);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(actual);
        var generator = db.GetService<IMigrationsSqlGenerator>();
        var expectedSql = string.Join("\n", generator.Generate(expected, after).Select(x => x.CommandText));
        var actualSql = string.Join("\n", generator.Generate(actual, after).Select(x => x.CommandText));
        foreach (var table in new[] { "guest_accounts", "guest_locations", "guest_request_usage", "guest_sessions", "provider_identity_cases" })
        {
            Assert.Contains($"CREATE TABLE public.{table}", expectedSql);
            Assert.Contains($"CREATE TABLE public.{table}", actualSql);
        }
        Assert.DoesNotContain("provider_schedules", expectedSql);
        Assert.DoesNotContain("provider_schedules", actualSql);
        Assert.DoesNotContain("quotations", expectedSql);
        Assert.DoesNotContain("quotations", actualSql);
        Assert.Equal(expected.Select(DescribeOperation).OrderBy(x => x, StringComparer.Ordinal),
            actual.Select(DescribeOperation).OrderBy(x => x, StringComparer.Ordinal));
        GuestPendingSchemaAssertions.AssertSnapshotMatches(db);
        var session = actual.OfType<CreateTableOperation>().Single(x => x.Name == "guest_sessions");
        var hash = Assert.Single(session.Columns, x => x.Name == "token_hash");
        Assert.Equal(64, hash.MaxLength);
        Assert.False(hash.IsNullable);
        Assert.DoesNotContain(session.Columns, x => x.Name is "token" or "session_token");
        Assert.Contains(session.CheckConstraints, x => x.Sql == "expires_at_utc > created_at_utc");
    }

    [Fact]
    public void GeneratedSqlProtectsAllNewTablesAndOwnershipWithoutChangingExistingData()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        foreach (var table in new[] { "guest_accounts", "guest_sessions", "guest_request_usage", "guest_locations", "provider_identity_cases" })
        {
            Assert.Contains($"ALTER TABLE public.{table} ENABLE ROW LEVEL SECURITY", sql);
            Assert.Contains($"REVOKE ALL PRIVILEGES ON TABLE public.{table} FROM PUBLIC", sql);
            Assert.Contains($"to_regclass('public.{table}')", sql);
        }
        foreach (var protection in new[] {
            "relowner = 'postgres'::regrole", "'anon', 'authenticated', 'service_role', 'authenticator'",
            "pg_has_role(client_role.oid, reachable.oid, 'SET')", "has_any_column_privilege", "pg_policy",
            "a.application_id = NEW.application_id AND a.user_id = NEW.user_id",
            "r.role_code = 'service_provider' AND r.scope = 'nearfix'",
            "ROW(NEW.application_id, NEW.user_id) IS DISTINCT FROM ROW(OLD.application_id, OLD.user_id)",
            "NEW.guest_id IS DISTINCT FROM OLD.guest_id", "trg_provider_identity_owner",
            "trg_guest_session_owner", "trg_guest_usage_owner", "trg_guest_location_owner",
            "SECURITY INVOKER SET search_path = pg_catalog, pg_temp", "AND NOT prosecdef",
            "REVOKE ALL PRIVILEGES ON FUNCTION", "has_function_privilege", "Backend lacks" })
            Assert.Contains(protection, sql);
        foreach (var forbidden in new[] { "CREATE POLICY", "DROP TABLE", "DROP COLUMN", "DELETE FROM", "TRUNCATE TABLE", "UPDATE public." })
            Assert.DoesNotContain(forbidden, sql);
    }

    [Fact]
    public void UpdatedPendingScriptIncludesAllRemainingMigrationsInSourceOrder()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        const string start = "20261128200713_AddNearFixBookings";
        var migrations = db.Database.GetMigrations().ToArray();
        Assert.Equal(42, migrations.Length);
        Assert.Equal(11, Array.IndexOf(migrations, start) + 1);
        var expected = migrations.Skip(11).ToArray();
        Assert.Equal(31, expected.Length);
        Assert.Equal("20261210142614_NearFixBookingTimersAndCancellationRequests", expected[^1]);
        var sql = db.GetService<IMigrator>().GenerateScript(start, "20261210142614_NearFixBookingTimersAndCancellationRequests");
        var actual = System.Text.RegularExpressions.Regex.Matches(sql, "VALUES \\('([0-9]{14}_[^']+)'",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant).Select(x => x.Groups[1].Value);
        Assert.Equal(expected, actual);
        Assert.Equal(31, sql.Split("START TRANSACTION;").Length - 1);
        Assert.Equal(31, sql.Split("COMMIT;").Length - 1);
    }
}
