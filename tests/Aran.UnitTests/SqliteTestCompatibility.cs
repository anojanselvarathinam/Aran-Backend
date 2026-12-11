using System.Globalization;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Aran.UnitTests;

internal static class SqliteTestCompatibility
{
    public static DbCommandInterceptor SchemaCommands { get; } = new SchemaCommandInterceptor();

    // Translate only explicitly identified PostgreSQL expressions that SQLite cannot model
    // faithfully. Keep EF metadata and production constraints unchanged; this is test-only DDL.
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
                "CONSTRAINT \"users_valid_account_status\" CHECK (account_status IN ('pending', 'active', 'inactive', 'suspended'))", StringComparison.Ordinal)
                .Replace("username ~ '^[A-Za-z0-9._-]+$'", "username NOT GLOB '*[^A-Za-z0-9._-]*'", StringComparison.Ordinal);

        // Microsoft.Data.Sqlite stores Decimal as TEXT. SQLite's direct TEXT-versus-number
        // comparison in this production CHECK constraint does not model PostgreSQL numeric.
        // Cast only the isolated test schema's check operands; this does not alter EF metadata
        // or the production PostgreSQL numeric(35,28) constraint.
        const string donationQuantityCheck = "CONSTRAINT \"CK_DonationItems_Quantity\" CHECK (\"Quantity\" > 0 AND \"Quantity\" <= 1000000)";
        const string sqliteDonationQuantityCheck = "CONSTRAINT \"CK_DonationItems_Quantity\" CHECK (CAST(\"Quantity\" AS NUMERIC) > 0 AND CAST(\"Quantity\" AS NUMERIC) <= 1000000)";
        if (sql.Contains(donationQuantityCheck, StringComparison.Ordinal))
            return sql.Replace(donationQuantityCheck, sqliteDonationQuantityCheck, StringComparison.Ordinal);

        // Same TEXT-versus-number issue for the decimal donation pickup coordinates.
        const string donationLatitude = "CONSTRAINT \"CK_Donations_LatitudeRange\" CHECK (\"CollectionLatitude\" IS NULL OR \"CollectionLatitude\" BETWEEN -90 AND 90)";
        const string donationLongitude = "CONSTRAINT \"CK_Donations_LongitudeRange\" CHECK (\"CollectionLongitude\" IS NULL OR \"CollectionLongitude\" BETWEEN -180 AND 180)";
        if (sql.Contains(donationLatitude, StringComparison.Ordinal))
            return sql
                .Replace(donationLatitude, "CONSTRAINT \"CK_Donations_LatitudeRange\" CHECK (\"CollectionLatitude\" IS NULL OR CAST(\"CollectionLatitude\" AS NUMERIC) BETWEEN -90 AND 90)", StringComparison.Ordinal)
                .Replace(donationLongitude, "CONSTRAINT \"CK_Donations_LongitudeRange\" CHECK (\"CollectionLongitude\" IS NULL OR CAST(\"CollectionLongitude\" AS NUMERIC) BETWEEN -180 AND 180)", StringComparison.Ordinal);

        const string inventoryBalances = "CONSTRAINT \"CK_InventoryItems_NonnegativeBalances\" CHECK (\"AvailableQuantity\" >= 0 AND \"ReservedQuantity\" >= 0 AND \"DistributedQuantity\" >= 0)";
        const string sqliteInventoryBalances = "CONSTRAINT \"CK_InventoryItems_NonnegativeBalances\" CHECK (CAST(\"AvailableQuantity\" AS NUMERIC) >= 0 AND CAST(\"ReservedQuantity\" AS NUMERIC) >= 0 AND CAST(\"DistributedQuantity\" AS NUMERIC) >= 0)";
        if (sql.Contains(inventoryBalances, StringComparison.Ordinal))
            return sql.Replace(inventoryBalances, sqliteInventoryBalances, StringComparison.Ordinal);

        const string receiptQuantity = "CONSTRAINT \"CK_InventoryReceipts_Quantity\" CHECK (\"ReceivedQuantity\" > 0 AND \"ReceivedQuantity\" <= 1000000)";
        const string sqliteReceiptQuantity = "CONSTRAINT \"CK_InventoryReceipts_Quantity\" CHECK (CAST(\"ReceivedQuantity\" AS NUMERIC) > 0 AND CAST(\"ReceivedQuantity\" AS NUMERIC) <= 1000000)";
        if (sql.Contains(receiptQuantity, StringComparison.Ordinal))
            return sql.Replace(receiptQuantity, sqliteReceiptQuantity, StringComparison.Ordinal);

        const string allocationQuantity = "CONSTRAINT \"CK_InventoryAllocations_Quantity\" CHECK (\"AllocatedQuantity\" > 0 AND \"AllocatedQuantity\" <= 1000000)";
        const string sqliteAllocationQuantity = "CONSTRAINT \"CK_InventoryAllocations_Quantity\" CHECK (CAST(\"AllocatedQuantity\" AS NUMERIC) > 0 AND CAST(\"AllocatedQuantity\" AS NUMERIC) <= 1000000)";
        if (sql.Contains(allocationQuantity, StringComparison.Ordinal))
            return sql.Replace(allocationQuantity, sqliteAllocationQuantity, StringComparison.Ordinal);

        // Decimal values are TEXT in Microsoft.Data.Sqlite; cast the delivery quantity check
        // only in the isolated test DDL so the production numeric precision/check stays intact.
        const string deliveryItemQuantities = "CONSTRAINT \"CK_DeliveryItems_Quantities\" CHECK (\"PlannedQuantity\" > 0 AND \"PlannedQuantity\" <= 1000000 AND \"PickedUpQuantity\" >= 0 AND \"PickedUpQuantity\" <= \"PlannedQuantity\" AND \"ConfirmedReceivedQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" <= \"PickedUpQuantity\")";
        const string sqliteDeliveryItemQuantities = "CONSTRAINT \"CK_DeliveryItems_Quantities\" CHECK (CAST(\"PlannedQuantity\" AS NUMERIC) > 0 AND CAST(\"PlannedQuantity\" AS NUMERIC) <= 1000000 AND CAST(\"PickedUpQuantity\" AS NUMERIC) >= 0 AND CAST(\"PickedUpQuantity\" AS NUMERIC) <= CAST(\"PlannedQuantity\" AS NUMERIC) AND CAST(\"ConfirmedReceivedQuantity\" AS NUMERIC) >= 0 AND CAST(\"ConfirmedReceivedQuantity\" AS NUMERIC) <= CAST(\"PickedUpQuantity\" AS NUMERIC))";
        if (sql.Contains(deliveryItemQuantities, StringComparison.Ordinal))
            return sql.Replace(deliveryItemQuantities, sqliteDeliveryItemQuantities, StringComparison.Ordinal);

        const string deliveryConfirmationQuantities = "CONSTRAINT \"CK_DeliveryConfirmations_Quantities\" CHECK (\"ConfirmedReceivedQuantity\" >= 0 AND \"MissingQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" + \"MissingQuantity\" <= 1000000)";
        const string sqliteDeliveryConfirmationQuantities = "CONSTRAINT \"CK_DeliveryConfirmations_Quantities\" CHECK (CAST(\"ConfirmedReceivedQuantity\" AS NUMERIC) >= 0 AND CAST(\"MissingQuantity\" AS NUMERIC) >= 0 AND CAST(\"ConfirmedReceivedQuantity\" AS NUMERIC) + CAST(\"MissingQuantity\" AS NUMERIC) <= 1000000)";
        if (sql.Contains(deliveryConfirmationQuantities, StringComparison.Ordinal))
            return sql.Replace(deliveryConfirmationQuantities, sqliteDeliveryConfirmationQuantities, StringComparison.Ordinal);

        const string transferQuantity = "CONSTRAINT \"CK_InventoryTransfers_Quantity\" CHECK (\"TransferQuantity\" > 0 AND \"TransferQuantity\" <= 1000000)";
        const string sqliteTransferQuantity = "CONSTRAINT \"CK_InventoryTransfers_Quantity\" CHECK (CAST(\"TransferQuantity\" AS NUMERIC) > 0 AND CAST(\"TransferQuantity\" AS NUMERIC) <= 1000000)";
        if (sql.Contains(transferQuantity, StringComparison.Ordinal))
            return sql.Replace(transferQuantity, sqliteTransferQuantity, StringComparison.Ordinal);

        const string transactionQuantities = "CONSTRAINT \"CK_InventoryTransactions_QuantitiesNonnegative\" CHECK (\"Quantity\" > 0 AND \"AvailableQuantityBefore\" >= 0 AND \"ReservedQuantityBefore\" >= 0 AND \"DistributedQuantityBefore\" >= 0 AND \"AvailableQuantityAfter\" >= 0 AND \"ReservedQuantityAfter\" >= 0 AND \"DistributedQuantityAfter\" >= 0)";
        const string sqliteTransactionQuantities = "CONSTRAINT \"CK_InventoryTransactions_QuantitiesNonnegative\" CHECK (CAST(\"Quantity\" AS NUMERIC) > 0 AND CAST(\"AvailableQuantityBefore\" AS NUMERIC) >= 0 AND CAST(\"ReservedQuantityBefore\" AS NUMERIC) >= 0 AND CAST(\"DistributedQuantityBefore\" AS NUMERIC) >= 0 AND CAST(\"AvailableQuantityAfter\" AS NUMERIC) >= 0 AND CAST(\"ReservedQuantityAfter\" AS NUMERIC) >= 0 AND CAST(\"DistributedQuantityAfter\" AS NUMERIC) >= 0)";
        if (sql.Contains(transactionQuantities, StringComparison.Ordinal))
            return sql.Replace(transactionQuantities, sqliteTransactionQuantities, StringComparison.Ordinal);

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
