using System.Reflection;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Aran.Api.Infrastructure.Persistence.Diagnostics;

/// <summary>
/// Performs the one-time reconciliation only when explicitly invoked. This
/// service is not registered with or called by the normal API startup path.
/// </summary>
public sealed class AuthenticationMigrationReconciler(
    AranDbContext dbContext,
    AuthenticationSchemaInspector inspector)
{
    private const string BaselineMigrationId = "20261126091113_AddAuthenticationBaseline";
    private const string TargetMigrationId = "20261126163906_SecureEmailOtpChallenges";
    private const string ApprovalEnvironmentVariable = "ARAN_AUTHENTICATION_RECONCILIATION_APPROVED";
    private const string HistoryResourceName =
        "Aran.Api.Infrastructure.Persistence.Migrations.AuthenticationReconciliation.sql";

    private static readonly string[] AuthenticationMigrations =
    [
        BaselineMigrationId,
        "20261126093325_AddUserRolesRoleIdIndex",
        "20261126095357_AddEmailOtpChallenges",
        TargetMigrationId
    ];

    private static readonly string[] ExistingNearFixMigrations =
    [
        "20261121214713_InitialNearFixServiceCategories",
        "20261123041237_AddNearFixProviders"
    ];

    private static readonly string[] ExistingModuleMigrations =
    [
        "20261127233441_AddCommonBackendWithSecurity",
        "20261128155037_AddNearFixProviderServices",
        "20261128175124_AddNearFixProviderServiceCoverage",
        "20261128190230_AddNearFixProviderAvailability",
        "20261128200713_AddNearFixBookings"
    ];

    private static readonly HashSet<string> ExistingTables =
    [
        "public.__EFMigrationsHistory", "public.users", "public.roles",
        "public.user_roles", "public.user_credentials", "public.user_profiles",
        "public.audit_logs", "public.notifications", "public.role_applications",
        "nearfix.service_categories", "nearfix.providers", "nearfix.provider_categories",
        "nearfix.services", "nearfix.provider_services",
        "nearfix.provider_inactivity_reminders", "nearfix.provider_reactivation_requests",
        "nearfix.provider_reminder_attempts", "nearfix.bookings",
        "nearfix.booking_messages", "nearfix.booking_status_history"
    ];

    private static readonly HashSet<string> BaselineDiscrepancies =
    [
        "Missing table public.email_otp_challenges.",
        "Missing expected index IX_user_roles_role_id on public.user_roles.",
        "roles_role_code_key is a unique constraint with a backing index; EF models it as a standalone unique index.",
        "users_normalized_login_identifier_key is a unique constraint with a backing index; EF models it as a standalone unique index."
    ];

    /// <summary>
    /// Reconciles the manually created baseline, then applies only the
    /// Authentication migrations through SecureEmailOtpChallenges.
    /// </summary>
    public async Task<AuthenticationSchemaInspection> ApplyAsync(
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable(ApprovalEnvironmentVariable),
                "YES",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Set {ApprovalEnvironmentVariable}=YES only after explicit approval to change the shared database.");
        }

        ValidateMigrationAssembly();

        return await AuthenticationReconciliationTransaction.RunAsync(dbContext.Database, async () =>
        {
            await dbContext.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", cancellationToken);
            await dbContext.Database.ExecuteSqlRawAsync("SET LOCAL statement_timeout = '120s'", cancellationToken);
            var before = await inspector.InspectInCurrentTransactionAsync(cancellationToken);
            ValidateBaselineOwnership(before);
            var appliedAuthenticationMigrations = GetAppliedAuthenticationMigrationPrefix(before);
            ValidateExactHistory(before, appliedAuthenticationMigrations);
            var original = await CaptureInventoryAsync(appliedAuthenticationMigrations >= 3, cancellationToken);

            if (appliedAuthenticationMigrations == AuthenticationMigrations.Length)
            {
                if (before.Discrepancies.Count != 0)
                    throw new InvalidOperationException(
                        "Authentication migration history is complete but the physical schema differs; refusing to repair it implicitly.");

                await ValidateBaselineIndexesAsync(cancellationToken);
                ValidateFinalState(before, before);
                return before;
            }

            ValidateOnlyKnownReconciliationDifferences(before, appliedAuthenticationMigrations);
            await NormalizeBaselineAsync(cancellationToken);

            var normalized = await inspector.InspectInCurrentTransactionAsync(cancellationToken);
            ValidateBaselineOwnership(normalized);
            ValidateExpectedDiscrepancies(normalized, appliedAuthenticationMigrations < 3);
            await ValidateBaselineIndexesAsync(cancellationToken);

            if (appliedAuthenticationMigrations == 0)
                await RecordHistoryAsync(BaselineMigrationId, cancellationToken);

            for (var index = Math.Max(1, appliedAuthenticationMigrations);
                 index < AuthenticationMigrations.Length; index++)
            {
                await ExecuteUpOnlyAsync(AuthenticationMigrations[index], cancellationToken);
                var physical = await inspector.InspectInCurrentTransactionAsync(cancellationToken);
                ValidateExpectedDiscrepancies(physical, index < 2);
                if (index == 3) ValidateOtpSecurity(physical);
                await RecordHistoryAsync(AuthenticationMigrations[index], cancellationToken);
            }

            var after = await inspector.InspectInCurrentTransactionAsync(cancellationToken);
            ValidateFinalState(before, after);
            var preserved = await CaptureInventoryAsync(true, cancellationToken);
            ValidatePreservation(original, preserved);
            return after;
        }, cancellationToken);
    }

    private void ValidateMigrationAssembly()
    {
        var migrations = dbContext.GetService<IMigrationsAssembly>().Migrations.Keys
            .OrderBy(migrationId => migrationId, StringComparer.Ordinal).ToArray();

        var required = ExistingNearFixMigrations
            .Concat(AuthenticationMigrations)
            .Concat(ExistingModuleMigrations)
            .OrderBy(migrationId => migrationId, StringComparer.Ordinal)
            .ToArray();

        if (!migrations.SequenceEqual(required, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The local migration assembly differs from the reviewed Authentication-only migration boundary.");
        }
    }

    private static void ValidateBaselineOwnership(AuthenticationSchemaInspection inspection)
    {
        var baselineTables = new HashSet<string>(
            ["users", "roles", "user_roles", "user_credentials", "user_profiles"],
            StringComparer.Ordinal);
        var actualBaselineTables = inspection.Tables
            .Where(table => baselineTables.Contains(Convert.ToString(table["table_name"])!))
            .ToArray();

        if (actualBaselineTables.Length != baselineTables.Count
            || actualBaselineTables.Any(table =>
                !string.Equals(
                    Convert.ToString(table["owner_name"]),
                    inspection.DatabaseRole,
                    StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "The connected database role does not own every inspected Authentication baseline table.");
        }
    }

    private static void ValidateOnlyKnownReconciliationDifferences(
        AuthenticationSchemaInspection inspection, int appliedPrefix)
    {
        var unknown = inspection.Discrepancies
            .Where(discrepancy => !BaselineDiscrepancies.Contains(discrepancy))
            .ToArray();
        if (unknown.Length != 0)
        {
            throw new InvalidOperationException(
                "Unexpected Authentication schema differences were found; refusing reconciliation.");
        }

        var otpMissing = inspection.Discrepancies.Contains("Missing table public.email_otp_challenges.");
        if (otpMissing != (appliedPrefix < 3)
            || (appliedPrefix >= 1 && inspection.Discrepancies.Any(d => d.Contains("IX_user_roles_role_id", StringComparison.Ordinal)))
            || (appliedPrefix >= 1 && inspection.Discrepancies.Any(d =>
                d.StartsWith("roles_role_code_key is a unique constraint", StringComparison.Ordinal)
                || d.StartsWith("users_normalized_login_identifier_key is a unique constraint", StringComparison.Ordinal))))
            throw new InvalidOperationException("Authentication schema does not match its recorded migration prefix.");

        var appliedIds = inspection.MigrationHistory
            .Select(row => Convert.ToString(row["migration_id"]))
            .ToHashSet(StringComparer.Ordinal);
        if (ExistingNearFixMigrations.Any(migrationId => !appliedIds.Contains(migrationId)))
        {
            throw new InvalidOperationException(
                "The known NearFix predecessor history is incomplete; refusing to stamp the Authentication baseline.");
        }
    }

    private static int GetAppliedAuthenticationMigrationPrefix(
        AuthenticationSchemaInspection inspection)
    {
        var appliedIds = inspection.MigrationHistory
            .Select(row => Convert.ToString(row["migration_id"]))
            .ToHashSet(StringComparer.Ordinal);
        var prefixLength = AuthenticationMigrations.TakeWhile(appliedIds.Contains).Count();

        if (AuthenticationMigrations.Skip(prefixLength).Any(appliedIds.Contains))
        {
            throw new InvalidOperationException(
                "Authentication migration history is not a contiguous prefix; refusing automatic reconciliation.");
        }

        return prefixLength;
    }

    private static void ValidateExactHistory(AuthenticationSchemaInspection inspection, int prefix)
    {
        var expected = ExistingNearFixMigrations.Concat(ExistingModuleMigrations)
            .Concat(AuthenticationMigrations.Take(prefix))
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var actual = inspection.MigrationHistory
            .Select(row => Convert.ToString(row["migration_id"])!)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException("Unexpected migration history; refusing reconciliation.");
    }

    private static void ValidateExpectedDiscrepancies(AuthenticationSchemaInspection inspection, bool otpMissing)
    {
        var expected = otpMissing ? ["Missing table public.email_otp_challenges."] : Array.Empty<string>();
        if (!inspection.Discrepancies.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException("Authentication physical schema differs from the expected migration stage.");
    }

    private async Task ExecuteUpOnlyAsync(string migrationId, CancellationToken cancellationToken)
    {
        var assembly = dbContext.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[migrationId], dbContext.Database.ProviderName!);
        if (migration.UpOperations.Any(operation => operation is DropTableOperation or DropColumnOperation))
            throw new InvalidOperationException("A destructive operation appeared in an Authentication Up migration.");
        var commands = dbContext.GetService<IMigrationsSqlGenerator>()
            .Generate(migration.UpOperations, migration.TargetModel);
        if (commands.Any(command => command.TransactionSuppressed))
            throw new InvalidOperationException("Authentication Up migration cannot run in one transaction.");
        foreach (var command in commands)
            await dbContext.Database.ExecuteSqlRawAsync(command.CommandText, cancellationToken);
    }

    private async Task NormalizeBaselineAsync(CancellationToken cancellationToken)
    {
        await using var resource = typeof(AuthenticationMigrationReconciler)
            .Assembly.GetManifestResourceStream(HistoryResourceName)
            ?? throw new InvalidOperationException("The Authentication baseline SQL resource is missing.");
        using var reader = new StreamReader(resource);
        var sql = await reader.ReadToEndAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private async Task RecordHistoryAsync(string migrationId, CancellationToken cancellationToken)
    {
        var productVersion = typeof(DbContext).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
            .Split('+', StringSplitOptions.TrimEntries)[0]
            ?? throw new InvalidOperationException("Unable to determine the EF Core product version.");

        var historyRepository = dbContext.GetService<IHistoryRepository>();
        var insertScript = historyRepository.GetInsertScript(
            new HistoryRow(migrationId, productVersion));

        await dbContext.Database.ExecuteSqlRawAsync(insertScript, cancellationToken);
    }

    private async Task ValidateBaselineIndexesAsync(CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var transaction = (NpgsqlTransaction)dbContext.Database.CurrentTransaction!.GetDbTransaction();
        await using var command = new NpgsqlCommand("""
            WITH expected(name, table_name, unique_index, definition) AS (VALUES
                ('roles_role_code_key', 'roles', true,
                 'CREATE UNIQUE INDEX roles_role_code_key ON public.roles USING btree (role_code)'),
                ('users_normalized_login_identifier_key', 'users', true,
                 'CREATE UNIQUE INDEX users_normalized_login_identifier_key ON public.users USING btree (normalized_login_identifier)'),
                ('IX_user_roles_role_id', 'user_roles', false,
                 'CREATE INDEX "IX_user_roles_role_id" ON public.user_roles USING btree (role_id)'))
            SELECT count(*) FROM expected e
            JOIN pg_class index_table ON index_table.oid = to_regclass(format('public.%I', e.name))
            JOIN pg_index i ON i.indexrelid = index_table.oid
            WHERE i.indrelid = format('public.%I', e.table_name)::regclass
              AND i.indisunique = e.unique_index AND i.indisvalid AND i.indisready AND i.indislive
              AND pg_get_indexdef(i.indexrelid) = e.definition
              AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = i.indexrelid)
            """, connection, transaction);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) != 3)
            throw new InvalidOperationException("Authentication baseline indexes are not the reviewed standalone indexes.");
    }

    private sealed record TableState(string Definition, long Rows, string DataHash);

    private async Task<IReadOnlyDictionary<string, TableState>> CaptureInventoryAsync(
        bool otpExpected, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var transaction = (NpgsqlTransaction)dbContext.Database.CurrentTransaction!.GetDbTransaction();
        var tables = new Dictionary<string, TableState>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("""
            SELECT n.nspname || '.' || c.relname AS name,
                   jsonb_build_object(
                       'owner', c.relowner, 'rls', c.relrowsecurity, 'force_rls', c.relforcerowsecurity,
                       'acl', c.relacl::text,
                       'columns', (SELECT jsonb_agg(jsonb_build_array(a.attname, a.atttypid,
                           a.atttypmod, a.attnotnull, a.attacl::text,
                           pg_get_expr(d.adbin, d.adrelid)) ORDER BY a.attnum)
                           FROM pg_attribute a LEFT JOIN pg_attrdef d
                             ON d.adrelid = a.attrelid AND d.adnum = a.attnum
                           WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped),
                       'constraints', (SELECT jsonb_agg(jsonb_build_array(x.conname,
                           pg_get_constraintdef(x.oid, true)) ORDER BY x.conname)
                           FROM pg_constraint x WHERE x.conrelid = c.oid),
                       'indexes', (SELECT jsonb_agg(pg_get_indexdef(i.indexrelid)
                           ORDER BY i.indexrelid::regclass::text)
                           FROM pg_index i WHERE i.indrelid = c.oid),
                       'triggers', (SELECT jsonb_agg(pg_get_triggerdef(t.oid)
                           ORDER BY t.tgname) FROM pg_trigger t
                           WHERE t.tgrelid = c.oid AND NOT t.tgisinternal),
                       'policies', (SELECT jsonb_agg(jsonb_build_array(p.polname, p.polcmd,
                           p.polpermissive, p.polroles, pg_get_expr(p.polqual, p.polrelid),
                           pg_get_expr(p.polwithcheck, p.polrelid)) ORDER BY p.polname)
                           FROM pg_policy p WHERE p.polrelid = c.oid))::text AS definition
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('public', 'nearfix') AND c.relkind IN ('r', 'p')
            ORDER BY n.nspname, c.relname
            """, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                tables.Add(reader.GetString(0), new TableState(reader.GetString(1), 0, string.Empty));
        }

        var expected = new HashSet<string>(ExistingTables, StringComparer.Ordinal);
        if (otpExpected) expected.Add("public.email_otp_challenges");
        if (!tables.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            throw new InvalidOperationException("Application table inventory differs from the reviewed database.");

        foreach (var name in tables.Keys.ToArray())
        {
            if (name == "public.__EFMigrationsHistory") continue;
            var parts = name.Split('.');
            var qualified = new NpgsqlCommandBuilder().QuoteIdentifier(parts[0]) + "."
                + new NpgsqlCommandBuilder().QuoteIdentifier(parts[1]);
            await using var rows = new NpgsqlCommand(
                $"SELECT to_jsonb(t)::text FROM {qualified} t ORDER BY to_jsonb(t)::text",
                connection, transaction);
            await using var reader = await rows.ExecuteReaderAsync(cancellationToken);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long rowCount = 0;
            while (await reader.ReadAsync(cancellationToken))
            {
                var bytes = Encoding.UTF8.GetBytes(reader.GetString(0));
                hash.AppendData(BitConverter.GetBytes(bytes.Length));
                hash.AppendData(bytes);
                rowCount++;
            }
            tables[name] = tables[name] with
            {
                Rows = rowCount,
                DataHash = Convert.ToHexString(hash.GetHashAndReset())
            };
        }
        return tables;
    }

    private static void ValidatePreservation(IReadOnlyDictionary<string, TableState> before,
        IReadOnlyDictionary<string, TableState> after)
    {
        if (!before.Keys.All(after.ContainsKey) || after.Count != before.Count +
            (before.ContainsKey("public.email_otp_challenges") ? 0 : 1))
            throw new InvalidOperationException("Existing application tables were not preserved.");
        foreach (var (name, original) in before)
        {
            var current = after[name];
            if (name != "public.__EFMigrationsHistory"
                && (original.Rows != current.Rows || original.DataHash != current.DataHash))
                throw new InvalidOperationException($"Application data changed in {name}.");
            if (name is not ("public.users" or "public.roles" or "public.user_roles"
                or "public.user_credentials" or "public.user_profiles" or "public.email_otp_challenges")
                && original.Definition != current.Definition)
                throw new InvalidOperationException($"An unrelated application object changed in {name}.");
        }
    }

    private static void ValidateFinalState(
        AuthenticationSchemaInspection before,
        AuthenticationSchemaInspection after)
    {
        if (after.Discrepancies.Count != 0)
        {
            throw new InvalidOperationException(
                "Authentication migrations completed but the final physical schema differs from the EF model.");
        }

        var appliedIds = after.MigrationHistory
            .Select(row => Convert.ToString(row["migration_id"]))
            .ToHashSet(StringComparer.Ordinal);
        if (AuthenticationMigrations.Any(migrationId => !appliedIds.Contains(migrationId)))
        {
            throw new InvalidOperationException(
                "Authentication migration history is incomplete after EF migration execution.");
        }
        ValidateExactHistory(after, AuthenticationMigrations.Length);

        foreach (var table in new[] { "users", "roles", "user_roles", "user_credentials", "user_profiles" })
        {
            if (!before.RowCounts.TryGetValue(table, out var beforeCount)
                || !after.RowCounts.TryGetValue(table, out var afterCount)
                || beforeCount != afterCount)
            {
                throw new InvalidOperationException(
                    $"The {table} row count changed during Authentication reconciliation.");
            }
        }

        ValidateOtpSecurity(after);
    }

    private static void ValidateOtpSecurity(AuthenticationSchemaInspection after)
    {
        if (after.Tables.SingleOrDefault(table =>
                Convert.ToString(table["table_name"]) == "email_otp_challenges") is not { } otpTable
            || !Convert.ToBoolean(otpTable["rls_enabled"]))
        {
            throw new InvalidOperationException(
                "The email OTP table is missing or row-level security is not enabled.");
        }

        var otpApiPrivileges = after.EffectivePrivileges.Where(privilege =>
            Convert.ToString(privilege["table_name"]) == "email_otp_challenges"
            && Convert.ToString(privilege["role_name"]) is "anon" or "authenticated" or "service_role");
        if (otpApiPrivileges.Any(privilege =>
                new[] { "can_select", "can_insert", "can_update", "can_delete", "can_truncate",
                    "can_references", "can_trigger", "can_select_column", "can_insert_column",
                    "can_update_column", "can_references_column" }
                    .Any(name => Convert.ToBoolean(privilege[name]))))
        {
            throw new InvalidOperationException(
                "A Supabase API role retains privileges on the email OTP table.");
        }
        if (after.Grants.Any(grant => Convert.ToString(grant["table_name"]) == "email_otp_challenges"
            && Convert.ToString(grant["grantee"]) == "PUBLIC")
            || after.Policies.Any(policy => Convert.ToString(policy["table_name"]) == "email_otp_challenges"))
            throw new InvalidOperationException("The email OTP table has unexpected public grants or RLS policies.");

        var baselineTruncate = after.EffectivePrivileges.Where(privilege =>
            Convert.ToString(privilege["table_name"]) is "users" or "roles" or "user_roles"
                or "user_credentials" or "user_profiles"
            && Convert.ToString(privilege["role_name"]) is "anon" or "authenticated" or "service_role");
        if (baselineTruncate.Any(privilege => Convert.ToBoolean(privilege["can_truncate"])))
        {
            throw new InvalidOperationException(
                "A Supabase API role retains TRUNCATE on an Authentication baseline table.");
        }
    }
}

/// <summary>One transaction for normalization, physical checks and history updates.</summary>
public static class AuthenticationReconciliationTransaction
{
    public static async Task<T> RunAsync<T>(DatabaseFacade database, Func<Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        try
        {
            var result = await work();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
