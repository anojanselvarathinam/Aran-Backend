using System.Globalization;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Aran.UnitTests;

internal static class SqliteTestCompatibility
{
    public static DbCommandInterceptor SchemaCommands { get; } = new SchemaCommandInterceptor();

    // Only these two verified PostgreSQL expressions are translated. Keep the EF model,
    // constraint names and enforcement intact; no application-query or production SQL changes.
    internal static string TranslateSchemaCommand(string sql)
    {
        const string roleCheck = "((role_code = 'admin'::text AND scope = 'shared'::text) OR " +
            "(role_code = 'normal_user'::text AND scope = 'shared'::text) OR " +
            "(role_code = 'service_provider'::text AND scope = 'nearfix'::text) OR " +
            "(role_code = 'donor'::text AND scope = 'rescuelink'::text) OR " +
            "(role_code = 'volunteer'::text AND scope = 'rescuelink'::text))";
        const string statusCheck = "account_status = ANY (ARRAY['pending'::text, 'active'::text, 'inactive'::text, 'suspended'::text])";
        if (sql.StartsWith("CREATE TABLE \"roles\" (", StringComparison.Ordinal))
            return sql.Replace($"CONSTRAINT \"roles_valid_role_scope\" CHECK ({roleCheck})",
                $"CONSTRAINT \"roles_valid_role_scope\" CHECK ({roleCheck.Replace("::text", "", StringComparison.Ordinal)})", StringComparison.Ordinal);
        if (sql.StartsWith("CREATE TABLE \"users\" (", StringComparison.Ordinal))
            return sql.Replace($"CONSTRAINT \"users_valid_account_status\" CHECK ({statusCheck})",
                "CONSTRAINT \"users_valid_account_status\" CHECK (account_status IN ('pending', 'active', 'inactive', 'suspended'))", StringComparison.Ordinal);
        return sql;
    }

    private sealed class SchemaCommandInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            if (command.Connection is SqliteConnection)
                command.CommandText = TranslateSchemaCommand(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(NonQueryExecuting(command, eventData, result));
    }

    public static void Register(SqliteConnection connection)
    {
        connection.CreateCollation("nearfix_service_category_name_ci",
            (left, right) => string.Compare(left, right, StringComparison.OrdinalIgnoreCase));

        // PostgreSQL's one-argument btrim removes spaces, not all .NET whitespace.
        connection.CreateFunction<string?, string?>("btrim", value => value?.Trim(' '),
            isDeterministic: true);
        connection.CreateFunction<string?, int?>("char_length", value => value?.Length,
            isDeterministic: true);
        // Test-side defaults only; now() does not emulate PostgreSQL transaction time.
        connection.CreateFunction("now", () => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        connection.CreateFunction("gen_random_uuid", () => Guid.NewGuid().ToString().ToUpperInvariant());
    }
}
