using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Aran.UnitTests;

internal static class SqliteTestCompatibility
{
    public static void Register(SqliteConnection connection)
    {
        connection.CreateCollation("nearfix_service_category_name_ci",
            (left, right) => string.Compare(left, right, StringComparison.OrdinalIgnoreCase));

        // PostgreSQL's one-argument btrim removes spaces, not all .NET whitespace.
        connection.CreateFunction<string?, string?>("btrim", value => value?.Trim(' '),
            isDeterministic: true);
        // Test-side defaults only; now() does not emulate PostgreSQL transaction time.
        connection.CreateFunction("now", () => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        connection.CreateFunction("gen_random_uuid", () => Guid.NewGuid().ToString().ToUpperInvariant());
    }
}
