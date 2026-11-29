using System.Data;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Aran.Api.Infrastructure.Persistence.Diagnostics;

/// <summary>
/// Reads Authentication schema metadata and row counts without running migrations.
/// Standalone inspection uses a read-only transaction; reconciliation can inspect
/// its own uncommitted changes through an existing transaction.
/// </summary>
public sealed class AuthenticationSchemaInspector(AranDbContext dbContext)
{
    private static readonly string[] AuthenticationTables =
    [
        "users",
        "roles",
        "user_roles",
        "user_credentials",
        "user_profiles",
        "email_otp_challenges"
    ];

    public async Task<AuthenticationSchemaInspection> InspectAsync(
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "Authentication schema inspection requires a context without an active transaction.");
        }

        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            var npgsqlTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
            await ExecuteAsync(
                (NpgsqlConnection)dbContext.Database.GetDbConnection(),
                npgsqlTransaction,
                "SET TRANSACTION READ ONLY",
                cancellationToken);

            var inspection = await InspectTransactionAsync(npgsqlTransaction, cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            return inspection;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    public Task<AuthenticationSchemaInspection> InspectInCurrentTransactionAsync(
        CancellationToken cancellationToken = default)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("An active reconciliation transaction is required.");
        return InspectTransactionAsync((NpgsqlTransaction)transaction.GetDbTransaction(), cancellationToken);
    }

    private async Task<AuthenticationSchemaInspection> InspectTransactionAsync(
        NpgsqlTransaction npgsqlTransaction, CancellationToken cancellationToken)
    {
            var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
            var inspection = new AuthenticationSchemaInspection(
                DatabaseRole: Convert.ToString((await ReadRowsAsync(connection, npgsqlTransaction,
                    "SELECT current_user AS database_role",
                    cancellationToken))[0]["database_role"])!,
                ExpectedModel: DescribeExpectedModel(dbContext.GetService<IDesignTimeModel>().Model),
                Tables: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT c.relname AS table_name,
                           owner_role.rolname AS owner_name,
                           c.relrowsecurity AS rls_enabled,
                           c.relforcerowsecurity AS force_rls
                    FROM pg_class AS c
                    JOIN pg_namespace AS n ON n.oid = c.relnamespace
                    JOIN pg_roles AS owner_role ON owner_role.oid = c.relowner
                    WHERE n.nspname = 'public'
                      AND c.relkind IN ('r', 'p')
                      AND c.relname = ANY (@table_names)
                    ORDER BY c.relname
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                Columns: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT table_name, column_name, data_type, udt_name,
                           is_nullable, column_default, character_maximum_length
                    FROM information_schema.columns
                    WHERE table_schema = 'public'
                      AND table_name = ANY (@table_names)
                    ORDER BY table_name, ordinal_position
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                Constraints: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT table_rel.relname AS table_name,
                           constraint_data.conname AS constraint_name,
                           constraint_data.contype AS constraint_type,
                           pg_get_constraintdef(constraint_data.oid, true) AS definition
                    FROM pg_constraint AS constraint_data
                    JOIN pg_class AS table_rel ON table_rel.oid = constraint_data.conrelid
                    JOIN pg_namespace AS schema_data ON schema_data.oid = table_rel.relnamespace
                    WHERE schema_data.nspname = 'public'
                      AND table_rel.relname = ANY (@table_names)
                    ORDER BY table_rel.relname, constraint_data.conname
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                EffectivePrivileges: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT table_rel.relname AS table_name,
                           role_data.rolname AS role_name,
                           has_table_privilege(role_data.oid, table_rel.oid, 'SELECT') AS can_select,
                           has_table_privilege(role_data.oid, table_rel.oid, 'INSERT') AS can_insert,
                           has_table_privilege(role_data.oid, table_rel.oid, 'UPDATE') AS can_update,
                           has_table_privilege(role_data.oid, table_rel.oid, 'DELETE') AS can_delete,
                           has_table_privilege(role_data.oid, table_rel.oid, 'TRUNCATE') AS can_truncate,
                           has_table_privilege(role_data.oid, table_rel.oid, 'REFERENCES') AS can_references,
                           has_table_privilege(role_data.oid, table_rel.oid, 'TRIGGER') AS can_trigger,
                           has_any_column_privilege(role_data.oid, table_rel.oid, 'SELECT') AS can_select_column,
                           has_any_column_privilege(role_data.oid, table_rel.oid, 'INSERT') AS can_insert_column,
                           has_any_column_privilege(role_data.oid, table_rel.oid, 'UPDATE') AS can_update_column,
                           has_any_column_privilege(role_data.oid, table_rel.oid, 'REFERENCES') AS can_references_column
                    FROM pg_class AS table_rel
                    JOIN pg_namespace AS schema_data ON schema_data.oid = table_rel.relnamespace
                    CROSS JOIN pg_roles AS role_data
                    WHERE schema_data.nspname = 'public'
                      AND table_rel.relname = ANY (@table_names)
                      AND role_data.rolname = ANY (ARRAY['anon', 'authenticated', 'service_role', 'postgres'])
                    ORDER BY table_rel.relname, role_data.rolname
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                Indexes: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT tablename AS table_name, indexname AS index_name, indexdef AS definition
                    FROM pg_indexes
                    WHERE schemaname = 'public'
                      AND tablename = ANY (@table_names)
                    ORDER BY tablename, indexname
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                MigrationHistory: await ReadMigrationHistoryAsync(
                    connection,
                    npgsqlTransaction,
                    cancellationToken),
                Policies: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT schemaname AS schema_name, tablename AS table_name,
                           policyname AS policy_name, permissive, roles, cmd,
                           qual, with_check
                    FROM pg_policies
                    WHERE schemaname = 'public'
                      AND tablename = ANY (@table_names)
                    ORDER BY tablename, policyname
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                Grants: await ReadRowsAsync(connection, npgsqlTransaction, """
                    SELECT table_rel.relname AS table_name,
                           COALESCE(grantee.rolname, 'PUBLIC') AS grantee,
                           acl.privilege_type,
                           acl.is_grantable
                    FROM pg_class AS table_rel
                    JOIN pg_namespace AS schema_data ON schema_data.oid = table_rel.relnamespace
                    CROSS JOIN LATERAL aclexplode(
                        COALESCE(table_rel.relacl, acldefault('r', table_rel.relowner))) AS acl
                    LEFT JOIN pg_roles AS grantee ON grantee.oid = acl.grantee
                    WHERE schema_data.nspname = 'public'
                      AND table_rel.relname = ANY (@table_names)
                    ORDER BY table_rel.relname, grantee.rolname, acl.privilege_type
                    """, cancellationToken, ("table_names", AuthenticationTables)),
                RowCounts: await ReadRowCountsAsync(connection, npgsqlTransaction, cancellationToken));

            return inspection with
            {
                Discrepancies = CompareExpectedSchema(
                    inspection.ExpectedModel,
                    inspection.Tables,
                    inspection.Columns,
                    inspection.Constraints,
                    inspection.Indexes)
            };
    }

    private static IReadOnlyList<ExpectedEntity> DescribeExpectedModel(IModel model)
    {
        return model.GetEntityTypes()
            .Where(entity => entity.GetSchema() == "public"
                && AuthenticationTables.Contains(entity.GetTableName(), StringComparer.Ordinal))
            .OrderBy(entity => entity.GetTableName(), StringComparer.Ordinal)
            .Select(entity =>
            {
                var store = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
                return new ExpectedEntity(
                    entity.GetTableName()!,
                    entity.GetProperties()
                        .Select(property => new ExpectedColumn(
                            property.GetColumnName(store)!,
                            property.GetColumnType(),
                            property.IsNullable,
                            property.GetDefaultValueSql(),
                            property.FindAnnotation(RelationalAnnotationNames.DefaultValue)?.Value?.ToString()))
                        .OrderBy(column => column.Name, StringComparer.Ordinal)
                        .ToArray(),
                    entity.GetKeys()
                        .Select(key => new ExpectedConstraint(key.GetName()!, key.IsPrimaryKey() ? "p" : "u"))
                        .Concat(entity.GetForeignKeys()
                            .Select(foreignKey => new ExpectedConstraint(foreignKey.GetConstraintName()!, "f")))
                        .Concat(entity.GetCheckConstraints()
                            .Select(check => new ExpectedConstraint(check.Name!, "c")))
                        .OrderBy(constraint => constraint.Name, StringComparer.Ordinal)
                        .ToArray(),
                    entity.GetIndexes()
                        .Select(index => new ExpectedIndex(
                            index.GetDatabaseName(),
                            index.IsUnique,
                            index.Properties.Select(property => property.GetColumnName(store)!).ToArray()))
                        .OrderBy(index => index.Name, StringComparer.Ordinal)
                        .ToArray());
            })
            .ToArray();
    }

    private static IReadOnlyList<string> CompareExpectedSchema(
        IReadOnlyList<ExpectedEntity> expectedModel,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> tables,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> columns,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> constraints,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> indexes)
    {
        var discrepancies = new List<string>();
        var actualTableNames = tables
            .Select(table => Convert.ToString(table["table_name"])!)
            .ToHashSet(StringComparer.Ordinal);
        var actualColumns = columns.ToDictionary(
            column => (Convert.ToString(column["table_name"])!, Convert.ToString(column["column_name"])!),
            column => column);
        var actualIndexes = indexes
            .Select(index => (Name: Convert.ToString(index["index_name"])!, Index: index))
            .ToDictionary(pair => pair.Name, pair => pair.Index, StringComparer.Ordinal);

        foreach (var entity in expectedModel)
        {
            if (!actualTableNames.Contains(entity.TableName))
            {
                discrepancies.Add($"Missing table public.{entity.TableName}.");
                continue;
            }

            foreach (var expectedColumn in entity.Columns)
            {
                if (!actualColumns.TryGetValue((entity.TableName, expectedColumn.Name), out var actualColumn))
                {
                    discrepancies.Add($"Missing column public.{entity.TableName}.{expectedColumn.Name}.");
                    continue;
                }

                var actualType = Convert.ToString(actualColumn["data_type"]);
                if (expectedColumn.StoreType is not null
                    && !string.Equals(expectedColumn.StoreType, actualType, StringComparison.OrdinalIgnoreCase))
                {
                    discrepancies.Add(
                        $"Column public.{entity.TableName}.{expectedColumn.Name} has type {actualType}; expected {expectedColumn.StoreType}.");
                }

                var actualNullable = string.Equals(
                    Convert.ToString(actualColumn["is_nullable"]), "YES", StringComparison.Ordinal);
                if (expectedColumn.IsNullable != actualNullable)
                {
                    discrepancies.Add(
                        $"Column public.{entity.TableName}.{expectedColumn.Name} nullability differs from the EF model.");
                }

                var expectedDefault = NormalizeDefault(expectedColumn.DefaultSql ?? expectedColumn.DefaultValue);
                var actualDefault = NormalizeDefault(Convert.ToString(actualColumn["column_default"]));
                if (!string.Equals(expectedDefault, actualDefault, StringComparison.OrdinalIgnoreCase))
                {
                    discrepancies.Add(
                        $"Column public.{entity.TableName}.{expectedColumn.Name} default differs from the EF model.");
                }
            }

            foreach (var expectedConstraint in entity.Constraints)
            {
                if (!constraints.Any(constraint =>
                        Convert.ToString(constraint["table_name"]) == entity.TableName
                        && Convert.ToString(constraint["constraint_name"]) == expectedConstraint.Name
                        && Convert.ToString(constraint["constraint_type"]) == expectedConstraint.Type))
                {
                    discrepancies.Add(
                        $"Missing expected constraint {expectedConstraint.Name} on public.{entity.TableName}.");
                }
            }

            foreach (var expectedIndex in entity.Indexes)
            {
                if (expectedIndex.Name is null || !actualIndexes.TryGetValue(expectedIndex.Name, out var actualIndex))
                {
                    discrepancies.Add(
                        $"Missing expected index {expectedIndex.Name ?? "(unnamed)"} on public.{entity.TableName}.");
                    continue;
                }

                var actualDefinition = Convert.ToString(actualIndex["definition"]) ?? string.Empty;
                var actualUnique = actualDefinition.StartsWith("CREATE UNIQUE INDEX", StringComparison.OrdinalIgnoreCase);
                if (expectedIndex.IsUnique != actualUnique)
                {
                    discrepancies.Add($"Index {expectedIndex.Name} uniqueness differs from the EF model.");
                }

                if (expectedIndex.IsUnique && constraints.Any(constraint =>
                        Convert.ToString(constraint["table_name"]) == entity.TableName
                        && Convert.ToString(constraint["constraint_name"]) == expectedIndex.Name
                        && Convert.ToString(constraint["constraint_type"]) == "u"))
                {
                    discrepancies.Add(
                        $"{expectedIndex.Name} is a unique constraint with a backing index; EF models it as a standalone unique index.");
                }
            }
        }

        return discrepancies;
    }

    private static string? NormalizeDefault(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value
            .Replace("::text", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("'", string.Empty, StringComparison.Ordinal)
            .Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim();

        return normalized.Length == 0 ? null : normalized;
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadMigrationHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var exists = await ReadRowsAsync(connection, transaction, """
            SELECT to_regclass('public."__EFMigrationsHistory"') IS NOT NULL AS history_exists
            """, cancellationToken);

        return exists.Count == 0 || !Convert.ToBoolean(exists[0]["history_exists"])
            ? []
            : await ReadRowsAsync(connection, transaction, """
                SELECT "MigrationId" AS migration_id, "ProductVersion" AS product_version
                FROM public."__EFMigrationsHistory"
                ORDER BY "MigrationId"
                """, cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<string, int>> ReadRowCountsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in AuthenticationTables)
        {
            var exists = await ReadRowsAsync(connection, transaction,
                "SELECT to_regclass(@qualified_name) IS NOT NULL AS table_exists",
                cancellationToken,
                ("qualified_name", "public.\"" + table + "\""));
            if (exists.Count == 0 || !Convert.ToBoolean(exists[0]["table_exists"]))
            {
                continue;
            }

            // Table names are selected exclusively from the constant allowlist above.
            var quotedTableName = new NpgsqlCommandBuilder().QuoteIdentifier(table);
            var rows = await ReadRowsAsync(connection, transaction,
                $"SELECT count(*) AS row_count FROM public.{quotedTableName}",
                cancellationToken);
            counts[table] = Convert.ToInt32(rows[0]["row_count"]);
        }

        return counts;
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadRowsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
            {
                row[reader.GetName(ordinal)] = reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

public sealed record AuthenticationSchemaInspection(
    string DatabaseRole,
    IReadOnlyList<ExpectedEntity> ExpectedModel,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Tables,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Constraints,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> EffectivePrivileges,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Indexes,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> MigrationHistory,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Policies,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Grants,
    IReadOnlyDictionary<string, int> RowCounts)
{
    public IReadOnlyList<string> Discrepancies { get; init; } = [];
}

public sealed record ExpectedEntity(
    string TableName,
    IReadOnlyList<ExpectedColumn> Columns,
    IReadOnlyList<ExpectedConstraint> Constraints,
    IReadOnlyList<ExpectedIndex> Indexes);

public sealed record ExpectedConstraint(string Name, string Type);

public sealed record ExpectedColumn(
    string Name,
    string? StoreType,
    bool IsNullable,
    string? DefaultSql,
    string? DefaultValue);

public sealed record ExpectedIndex(
    string? Name,
    bool IsUnique,
    IReadOnlyList<string> Columns);
