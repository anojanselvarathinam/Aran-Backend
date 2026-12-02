using System.Reflection;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

public sealed class AuthenticationReconciliationTests
{
    private static readonly string[] AppliedModules =
    [
        "20261121214713_InitialNearFixServiceCategories",
        "20261123041237_AddNearFixProviders",
        "20261127233441_AddCommonBackendWithSecurity",
        "20261128155037_AddNearFixProviderServices",
        "20261128175124_AddNearFixProviderServiceCoverage",
        "20261128190230_AddNearFixProviderAvailability",
        "20261128200713_AddNearFixBookings"
    ];

    private static readonly string[] Authentication =
    [
        "20261126091113_AddAuthenticationBaseline",
        "20261126093325_AddUserRolesRoleIdIndex",
        "20261126095357_AddEmailOtpChallenges",
        "20261126163906_SecureEmailOtpChallenges"
    ];

    [Fact]
    public void ForwardPlanAcceptsExactlySevenExistingMigrationsAndIsRepeatable()
    {
        for (var prefix = 0; prefix <= Authentication.Length; prefix++)
        {
            var inspection = Inspection(AppliedModules.Concat(Authentication.Take(prefix)));
            Assert.Equal(prefix, InvokePrefix(inspection));
            InvokeHistoryGuard(inspection, prefix);
        }
    }

    [Fact]
    public void HistoryGuardRejectsMissingOrUnexpectedLaterMigrations()
    {
        Assert.Throws<TargetInvocationException>(() => InvokeHistoryGuard(
            Inspection(AppliedModules.Skip(1)), 0));
        Assert.Throws<TargetInvocationException>(() => InvokeHistoryGuard(
            Inspection(AppliedModules.Append("unexpected_migration")), 0));
        Assert.Throws<TargetInvocationException>(() => InvokePrefix(
            Inspection(AppliedModules.Append(Authentication[1]))));
    }

    [Fact]
    public void RecordedBaselineRejectsMissingPhysicalRoleLookupIndex()
    {
        var inspection = Inspection(AppliedModules.Append(Authentication[0])) with
        {
            Discrepancies =
            [
                "Missing table public.email_otp_challenges.",
                "Missing expected index IX_user_roles_role_id on public.user_roles."
            ]
        };
        Assert.Throws<TargetInvocationException>(() => typeof(AuthenticationMigrationReconciler)
            .GetMethod("ValidateOnlyKnownReconciliationDifferences",
                BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [inspection, 1]));
    }

    [Fact]
    public void OnlyReviewedAuthenticationUpOperationsGenerateTransactionalForwardSql()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql().Options);
        var assembly = db.GetService<IMigrationsAssembly>();
        var generator = db.GetService<IMigrationsSqlGenerator>();
        foreach (var id in Authentication.Skip(1))
        {
            var migration = assembly.CreateMigration(assembly.Migrations[id], db.Database.ProviderName!);
            Assert.DoesNotContain(migration.UpOperations,
                operation => operation is DropTableOperation or DropColumnOperation);
            var commands = generator.Generate(migration.UpOperations, migration.TargetModel);
            Assert.NotEmpty(commands);
            Assert.All(commands, command =>
            {
                Assert.False(command.TransactionSuppressed);
                Assert.DoesNotContain("DROP TABLE", command.CommandText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("DELETE FROM \"__EFMigrationsHistory\"", command.CommandText,
                    StringComparison.OrdinalIgnoreCase);
            });
        }
    }

    [Fact]
    public void PreservationGuardAcceptsOnlyTheNewOtpTableAndUnchangedExistingData()
    {
        var before = new[]
        {
            ("public.users", "auth", 6L, "user-hash"),
            ("nearfix.bookings", "module-schema", 0L, "booking-hash")
        };
        var after = before.Append(("public.email_otp_challenges", "otp", 0L, "otp-hash")).ToArray();
        InvokePreservation(before, after);
        Assert.Throws<TargetInvocationException>(() => InvokePreservation(before,
            after.Select(row => row.Item1 == "public.users"
                ? (row.Item1, row.Item2, row.Item3, "changed-user-data") : row).ToArray()));
        Assert.Throws<TargetInvocationException>(() => InvokePreservation(before,
            after.Select(row => row.Item1 == "nearfix.bookings"
                ? (row.Item1, "changed-module-schema", row.Item3, row.Item4) : row).ToArray()));
        Assert.Throws<TargetInvocationException>(() => InvokePreservation(before,
            after.Where(row => row.Item1 != "nearfix.bookings").ToArray()));
    }

    [Fact]
    public async Task TransactionRunnerRollsBackPhysicalAndHistoryWritesOnFailure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new DbContext(new DbContextOptionsBuilder<DbContext>()
            .UseSqlite(connection).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE reconciliation_probe (id INTEGER PRIMARY KEY)");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AuthenticationReconciliationTransaction.RunAsync(db.Database, async () =>
            {
                await db.Database.ExecuteSqlRawAsync("INSERT INTO reconciliation_probe (id) VALUES (1)");
                return await Task.FromException<int>(
                    new InvalidOperationException("Simulated validation failure"));
            }));

        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM reconciliation_probe").SingleAsync());
    }

    private static void InvokePreservation(
        IEnumerable<(string Name, string Definition, long Rows, string Hash)> before,
        IEnumerable<(string Name, string Definition, long Rows, string Hash)> after)
    {
        var stateType = typeof(AuthenticationMigrationReconciler)
            .GetNestedType("TableState", BindingFlags.NonPublic)!;
        var dictionaryType = typeof(Dictionary<,>).MakeGenericType(typeof(string), stateType);
        object MakeDictionary(IEnumerable<(string Name, string Definition, long Rows, string Hash)> values)
        {
            var dictionary = Activator.CreateInstance(dictionaryType)!;
            var add = dictionaryType.GetMethod("Add")!;
            foreach (var (name, definition, rows, hash) in values)
                add.Invoke(dictionary, [name, Activator.CreateInstance(stateType,
                    [definition, rows, hash])]);
            return dictionary;
        }
        typeof(AuthenticationMigrationReconciler)
            .GetMethod("ValidatePreservation", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [MakeDictionary(before), MakeDictionary(after)]);
    }

    private static int InvokePrefix(AuthenticationSchemaInspection inspection)
        => (int)typeof(AuthenticationMigrationReconciler)
            .GetMethod("GetAppliedAuthenticationMigrationPrefix", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [inspection])!;

    private static void InvokeHistoryGuard(AuthenticationSchemaInspection inspection, int prefix)
        => typeof(AuthenticationMigrationReconciler)
            .GetMethod("ValidateExactHistory", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [inspection, prefix]);

    private static AuthenticationSchemaInspection Inspection(IEnumerable<string> history)
    {
        var rows = history.Select(id => (IReadOnlyDictionary<string, object?>)
            new Dictionary<string, object?> { ["migration_id"] = id }).ToArray();
        return new AuthenticationSchemaInspection("postgres", [], [], [], [], [], [], rows,
            [], [], new Dictionary<string, int>());
    }
}
