using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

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

        var before = await inspector.InspectAsync(cancellationToken);
        ValidateBaselineOwnership(before);
        var appliedAuthenticationMigrations = GetAppliedAuthenticationMigrationPrefix(before);

        if (appliedAuthenticationMigrations == AuthenticationMigrations.Length)
        {
            if (before.Discrepancies.Count != 0)
            {
                throw new InvalidOperationException(
                    "Authentication migration history is complete but the physical schema differs; refusing to repair it implicitly.");
            }

            return before;
        }

        ValidateOnlyKnownReconciliationDifferences(before);
        await NormalizeBaselineAsync(cancellationToken);

        var normalized = await inspector.InspectAsync(cancellationToken);
        ValidateBaselineOwnership(normalized);
        if (normalized.Discrepancies.Any(discrepancy =>
                discrepancy != "Missing table public.email_otp_challenges."))
        {
            throw new InvalidOperationException(
                "Authentication baseline does not match the EF model after normalization; the baseline history row was not recorded.");
        }

        if (appliedAuthenticationMigrations == 0)
        {
            await RecordBaselineThroughEfAsync(cancellationToken);
        }

        // The explicit target bounds EF's work. It cannot apply the later
        // Common Backend migration from this repository's migration assembly.
        await dbContext.Database.GetService<IMigrator>()
            .MigrateAsync(TargetMigrationId, cancellationToken);

        var after = await inspector.InspectAsync(cancellationToken);
        ValidateFinalState(before, after);
        return after;
    }

    private void ValidateMigrationAssembly()
    {
        var migrations = dbContext.GetService<IMigrationsAssembly>().Migrations.Keys
            .Where(migrationId => string.Compare(
                migrationId,
                TargetMigrationId,
                StringComparison.Ordinal) <= 0)
            .OrderBy(migrationId => migrationId, StringComparer.Ordinal)
            .ToArray();

        var required = ExistingNearFixMigrations
            .Concat(AuthenticationMigrations)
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
        AuthenticationSchemaInspection inspection)
    {
        var unknown = inspection.Discrepancies
            .Where(discrepancy => !BaselineDiscrepancies.Contains(discrepancy))
            .ToArray();
        if (unknown.Length != 0)
        {
            throw new InvalidOperationException(
                "Unexpected Authentication schema differences were found; refusing reconciliation.");
        }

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

    private async Task NormalizeBaselineAsync(CancellationToken cancellationToken)
    {
        await using var resource = typeof(AuthenticationMigrationReconciler)
            .Assembly.GetManifestResourceStream(HistoryResourceName)
            ?? throw new InvalidOperationException("The Authentication baseline SQL resource is missing.");
        using var reader = new StreamReader(resource);
        var sql = await reader.ReadToEndAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private async Task RecordBaselineThroughEfAsync(CancellationToken cancellationToken)
    {
        var productVersion = typeof(DbContext).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
            .Split('+', StringSplitOptions.TrimEntries)[0]
            ?? throw new InvalidOperationException("Unable to determine the EF Core product version.");

        var historyRepository = dbContext.GetService<IHistoryRepository>();
        var insertScript = historyRepository.GetInsertScript(
            new HistoryRow(BaselineMigrationId, productVersion));

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync(insertScript, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
                new[] { "can_select", "can_insert", "can_update", "can_delete", "can_truncate" }
                    .Any(name => Convert.ToBoolean(privilege[name]))))
        {
            throw new InvalidOperationException(
                "A Supabase API role retains privileges on the email OTP table.");
        }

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
