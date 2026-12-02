using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

// Offline contracts only. These tests do not execute PostgreSQL triggers, RLS, or grants.
[Trait("Category", "OfflineMigration")]
public sealed class CommonBackendMigrationTests
{
    private const string Previous = "20261126163906_SecureEmailOtpChallenges";
    private const string Current = "20261127233441_AddCommonBackendWithSecurity";
    private static readonly string[] Tables = ["audit_logs", "notifications", "role_applications"];

    private static AranDbContext Context() => new AranDbContextFactory().CreateDbContext([]);
    private static Migration Migration() => new AddCommonBackendWithSecurity
    {
        ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL"
    };

    [Fact]
    public void DesignTimeFactoryIsOfflineAndSnapshotMatchesCurrentModel()
    {
        using var db = Context();
        Assert.True(string.IsNullOrEmpty(db.Database.GetConnectionString()));
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var initialized = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot, designTime: true);
        var current = db.GetService<IDesignTimeModel>().Model;
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(initialized.GetRelationalModel(), current.GetRelationalModel()));
    }

    [Fact]
    public void StructuralOperationsExactlyMatchThePreviousMigrationToCurrentModelDifference()
    {
        using var db = Context();
        var assembly = db.GetService<IMigrationsAssembly>();
        var previous = assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel;
        previous = db.GetService<IModelRuntimeInitializer>().Initialize(previous, designTime: true);
        // Compare this historical migration to its frozen target, not later modules' models.
        var current = db.GetService<IModelRuntimeInitializer>().Initialize(Migration().TargetModel, designTime: true);
        var expected = db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(previous.GetRelationalModel(), current.GetRelationalModel());
        var actual = Migration().UpOperations.Where(x => x is not SqlOperation).ToArray();

        Assert.Equal(14, expected.Count);
        Assert.Equal(14, actual.Length);
        Assert.Equal(3, actual.OfType<CreateTableOperation>().Count());
        Assert.Equal(11, actual.OfType<CreateIndexOperation>().Count());
        // Designer snapshots order columns alphabetically; physical column order is not
        // part of this schema contract. Preserve comparison of every definition and key.
        foreach (var table in expected.Concat(actual).OfType<CreateTableOperation>())
        {
            table.Columns.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            table.CheckConstraints.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            table.ForeignKeys.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        }
        var generator = db.GetService<IMigrationsSqlGenerator>();
        Assert.Equal(generator.Generate(expected, current).Select(x => x.CommandText),
            generator.Generate(actual, current).Select(x => x.CommandText));
    }

    [Theory]
    [InlineData("audit_logs", 9, 3, 0, 4)]
    [InlineData("notifications", 10, 4, 1, 2)]
    [InlineData("role_applications", 10, 6, 3, 5)]
    public void TablesHaveOnlyApprovedColumnsChecksForeignKeysAndIndexes(
        string name, int columns, int checks, int foreignKeys, int indexes)
    {
        var operations = Migration().UpOperations;
        var table = Assert.Single(operations.OfType<CreateTableOperation>(), x => x.Name == name);
        Assert.Equal("public", table.Schema);
        Assert.Equal(columns, table.Columns.Count);
        Assert.Equal(checks, table.CheckConstraints.Count);
        Assert.Equal(foreignKeys, table.ForeignKeys.Count);
        Assert.NotNull(table.PrimaryKey);
        Assert.Equal(indexes, operations.OfType<CreateIndexOperation>().Count(x => x.Table == name));
    }

    [Fact]
    public void ForeignKeysPreserveNotificationCascadeAndApplicationHistoryRestrictions()
    {
        var tables = Migration().UpOperations.OfType<CreateTableOperation>().ToArray();
        var notification = Assert.Single(tables.Single(x => x.Name == "notifications").ForeignKeys);
        Assert.Equal("users", notification.PrincipalTable);
        Assert.Equal("public", notification.PrincipalSchema);
        Assert.Equal(ReferentialAction.Cascade, notification.OnDelete);
        Assert.All(tables.Single(x => x.Name == "role_applications").ForeignKeys,
            fk => Assert.Equal(ReferentialAction.Restrict, fk.OnDelete));
        Assert.Empty(tables.Single(x => x.Name == "audit_logs").ForeignKeys);
    }

    [Fact]
    public void PendingUniquenessAndHistoryOrderingRemainIntact()
    {
        var indexes = Migration().UpOperations.OfType<CreateIndexOperation>().ToArray();
        var pending = Assert.Single(indexes, x => x.IsUnique);
        Assert.Equal("ux_role_applications_pending", pending.Name);
        Assert.Equal(new[] { "user_id", "role_id" }, pending.Columns);
        Assert.Equal("status = 'Pending'", pending.Filter);
        Assert.Empty(indexes.Single(x => x.Name == "ix_audit_logs_history").IsDescending!);
        Assert.Equal(new[] { false, true, true },
            indexes.Single(x => x.Name == "ix_notifications_user_history").IsDescending);
        Assert.Equal(new[] { false, false, true, true },
            indexes.Single(x => x.Name == "ix_notifications_user_unread_history").IsDescending);
    }

    [Fact]
    public void SecurityPreconditionsRunBeforeAnyTableCreationAndAllOperationsAreTransactional()
    {
        var operations = Migration().UpOperations;
        var preconditions = Assert.IsType<SqlOperation>(operations[0]).Sql;
        Assert.Contains("current_user <> 'postgres'", preconditions);
        Assert.Contains("public.\"__EFMigrationsHistory\"", preconditions);
        Assert.Contains("20261121214713_InitialNearFixServiceCategories", preconditions);
        Assert.Contains("20261123041237_AddNearFixProviders", preconditions);
        Assert.DoesNotContain("20261126091113_AddAuthenticationBaseline", preconditions);
        Assert.DoesNotContain("20261126093325_AddUserRolesRoleIdIndex", preconditions);
        Assert.DoesNotContain("20261126095357_AddEmailOtpChallenges", preconditions);
        Assert.DoesNotContain("20261126163906_SecureEmailOtpChallenges", preconditions);
        Assert.Contains("'public.users'", preconditions);
        Assert.Contains("'public.roles'", preconditions);
        Assert.Contains("'public.user_roles'", preconditions);
        Assert.Contains("pg_attribute", preconditions); // Required columns, types and nullability.
        Assert.Contains("k.contype = 'p'", preconditions);
        Assert.Contains("i.indisunique AND i.indisvalid", preconditions);
        Assert.Contains("k.contype = 'f' AND k.convalidated", preconditions);
        Assert.Contains("has_table_privilege(current_user, 'public.user_roles', 'INSERT')", preconditions);
        Assert.Contains("c.relrowsecurity AND NOT c.relforcerowsecurity", preconditions);
        Assert.Equal(5, operations.OfType<SqlOperation>().Count());
        Assert.All(operations.OfType<SqlOperation>(), sql => Assert.False(sql.SuppressTransaction));
        Assert.Contains("Fail closed", Assert.IsType<SqlOperation>(operations[^1]).Sql);
    }

    [Fact]
    public void AuditSqlGuardsEveryOrdinaryMutationWithoutAnInsertTriggerOrDefinerBypass()
    {
        var sql = Migration().UpOperations.OfType<SqlOperation>()
            .Single(x => x.Sql.Contains("CREATE FUNCTION public.common_backend_reject_audit_mutation()")).Sql;
        Assert.Contains("BEFORE UPDATE OR DELETE OR TRUNCATE ON public.audit_logs", sql);
        Assert.Contains("FOR EACH STATEMENT", sql);
        Assert.Contains("RAISE EXCEPTION", sql);
        Assert.Contains("ERRCODE = '42501'", sql);
        Assert.Contains("SECURITY INVOKER", sql);
        Assert.DoesNotContain("INSERT", sql);
        Assert.DoesNotContain("SECURITY DEFINER", sql);
    }

    [Fact]
    public void NotificationSqlPreservesTheFirstReadTimestampAndAllowsIdempotentUpdates()
    {
        var sql = Migration().UpOperations.OfType<SqlOperation>()
            .Single(x => x.Sql.Contains("CREATE FUNCTION public.common_backend_guard_notification_read_state()")).Sql;
        Assert.Contains("IF OLD.is_read AND (NEW.is_read IS DISTINCT FROM TRUE", sql);
        Assert.Contains("NEW.read_at IS DISTINCT FROM OLD.read_at)", sql);
        Assert.Contains("ERRCODE = '23514'", sql);
        Assert.Contains("BEFORE UPDATE ON public.notifications", sql);
        Assert.Contains("FOR EACH ROW", sql);
        Assert.Contains("RETURN NEW;", sql);
        Assert.Contains("SECURITY INVOKER", sql);
        Assert.Contains("SET search_path = pg_catalog, pg_temp", sql);
        Assert.DoesNotContain("DELETE", sql); // Preserve the existing recipient FK cascade.
        Assert.Contains("common_backend_guard_notification_read_state",
            Assert.IsType<SqlOperation>(Migration().UpOperations[^1]).Sql);
    }

    [Fact]
    public void ApplicationSqlGuardsInitialStateTransitionsImmutableFieldsAndHistoryRemoval()
    {
        var sql = Migration().UpOperations.OfType<SqlOperation>()
            .Single(x => x.Sql.Contains("CREATE FUNCTION public.common_backend_guard_role_application()")).Sql;
        Assert.Contains("NEW.status IS DISTINCT FROM 'Pending'", sql);
        Assert.Contains("OLD.status <> 'Pending'", sql);
        Assert.Contains("NEW.status NOT IN ('Withdrawn', 'Approved', 'Rejected')", sql);
        Assert.Contains("ROW(NEW.application_id, NEW.user_id, NEW.role_id, NEW.reason, NEW.created_at)", sql);
        Assert.Contains("IS DISTINCT FROM", sql);
        Assert.Contains("TG_OP IN ('DELETE', 'TRUNCATE')", sql);
        Assert.Contains("BEFORE INSERT OR UPDATE OR DELETE ON public.role_applications", sql);
        Assert.Contains("BEFORE TRUNCATE ON public.role_applications", sql);
        Assert.Contains("NEW.updated_at < OLD.updated_at", sql);
        Assert.DoesNotContain("INSERT INTO", sql); // No second assignment path or transaction.
        Assert.DoesNotContain("user_roles", sql);
    }

    [Fact]
    public void AccessSqlRestrictsOnlyNewObjectsAndChecksInheritedAndColumnPrivileges()
    {
        var sql = Assert.IsType<SqlOperation>(Migration().UpOperations[^1]).Sql;
        Assert.Contains("ARRAY['audit_logs', 'notifications', 'role_applications']", sql);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", sql);
        Assert.Contains("REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC", sql);
        Assert.Contains("aclexplode", sql);
        Assert.Contains("has_any_column_privilege", sql);
        Assert.Contains("pg_has_role(client_role.oid, reachable.oid, 'SET')", sql);
        Assert.Contains("pg_has_role(client_role.oid, reachable.oid, 'USAGE')", sql);
        Assert.Contains("MAINTAIN", sql);
        foreach (var role in new[] { "anon", "authenticated", "service_role", "authenticator" })
            Assert.Contains($"'{role}'", sql);
        Assert.Contains("has_function_privilege", sql);
        Assert.Contains("REVOKE ALL PRIVILEGES ON FUNCTION public.%I() FROM PUBLIC", sql);
        Assert.DoesNotContain("ALTER DEFAULT PRIVILEGES", sql);
        Assert.DoesNotContain("CREATE POLICY", sql);
        Assert.DoesNotContain("auth.uid", sql);
        Assert.DoesNotContain("CREATE ROLE", sql);
    }

    [Fact]
    public void DownDropsOnlyIntroducedTablesAndFunctionsWithoutCascade()
    {
        var operations = Migration().DownOperations;
        Assert.Equal(6, operations.Count);
        Assert.Equal(Tables, operations.OfType<DropTableOperation>().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.All(operations.OfType<DropTableOperation>(), x => Assert.Equal("public", x.Schema));
        Assert.All(operations.Take(3), x => Assert.IsType<DropTableOperation>(x));
        Assert.Equal(new[]
        {
            "DROP FUNCTION public.common_backend_reject_audit_mutation();",
            "DROP FUNCTION public.common_backend_guard_role_application();",
            "DROP FUNCTION public.common_backend_guard_notification_read_state();"
        }, operations.OfType<SqlOperation>().Select(x => x.Sql));
        Assert.All(operations.OfType<SqlOperation>(), x => Assert.DoesNotContain("CASCADE", x.Sql));
    }

    [Fact]
    public void OfflineMigrationScriptsKeepGuardsAndAclChangesBeforeHistoryCommit()
    {
        using var db = Context();
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(Previous, Current);
        Assert.Contains("START TRANSACTION;", up);
        Assert.Contains("COMMIT;", up);
        Assert.Contains("CREATE TABLE public.audit_logs", up);
        Assert.Contains("CREATE TRIGGER trg_audit_logs_append_only", up);
        Assert.Contains("CREATE TRIGGER trg_role_applications_history", up);
        Assert.Contains("CREATE TRIGGER trg_notifications_read_state", up);
        var guard = up.IndexOf("$common_backend_access$", StringComparison.Ordinal);
        var history = up.IndexOf("INSERT INTO \"__EFMigrationsHistory\"", StringComparison.Ordinal);
        Assert.True(guard >= 0 && history > guard);
        Assert.True(up.IndexOf("COMMIT;", StringComparison.Ordinal) > history);
        var down = migrator.GenerateScript(Current, Previous);
        Assert.Contains("DROP TABLE public.audit_logs", down);
        Assert.True(down.IndexOf("DROP TABLE public.role_applications", StringComparison.Ordinal)
            < down.IndexOf("DROP FUNCTION public.common_backend_guard_role_application", StringComparison.Ordinal));
        Assert.DoesNotContain("DROP TABLE public.users", down);
        Assert.DoesNotContain("DROP TABLE nearfix.", down);
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
