using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

// Offline model/SQL contracts and a SQLite analogue, not PostgreSQL integration tests.
public sealed class ProviderServiceCoverageMigrationTests
{
    private const string Previous = "20261128155037_AddNearFixProviderServices";
    private const string Current = "20261128175124_AddNearFixProviderServiceCoverage";
    private static AddNearFixProviderServiceCoverage Migration() => new() { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };

    [Fact]
    public void MigrationAddsOnlyNullableIntegerAndCheckWithNoDefaultAndMatchesSnapshot()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        Assert.True(string.IsNullOrEmpty(db.Database.GetConnectionString()));
        var assembly = db.GetService<IMigrationsAssembly>();
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var before = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel, designTime: true);
        var model = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Current], db.Database.ProviderName!).TargetModel, designTime: true);
        var differ = db.GetService<IMigrationsModelDiffer>();
        var expected = differ.GetDifferences(before.GetRelationalModel(), model.GetRelationalModel());
        var actual = Migration().UpOperations;
        Assert.Equal(2, actual.Count);
        var column = Assert.Single(actual.OfType<AddColumnOperation>());
        Assert.Equal("nearfix", column.Schema); Assert.Equal("providers", column.Table);
        Assert.Equal("service_radius_km", column.Name); Assert.Equal(typeof(int), column.ClrType);
        Assert.Equal("integer", column.ColumnType); Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue); Assert.Null(column.DefaultValueSql);
        var check = Assert.Single(actual.OfType<AddCheckConstraintOperation>());
        Assert.Equal("nearfix", check.Schema); Assert.Equal("providers", check.Table);
        Assert.Equal("service_radius_km IS NULL OR service_radius_km BETWEEN 1 AND 100", check.Sql);
        var generator = db.GetService<IMigrationsSqlGenerator>();
        Assert.Equal(generator.Generate(expected, model).Select(x => x.CommandText), generator.Generate(actual, model).Select(x => x.CommandText));
        var snapshot = initializer.Initialize(assembly.ModelSnapshot!.Model, designTime: true);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(differ.GetDifferences(snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db);
    }

    [Fact]
    public void SqlIsAdditiveTransactionalAndDoesNotChangeSecurityOrOtherColumns()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.StartsWith("START TRANSACTION;", sql); Assert.Contains("COMMIT;", sql);
        Assert.Contains("ALTER TABLE nearfix.providers ADD service_radius_km integer;", sql);
        Assert.Contains("ADD CONSTRAINT ck_providers_service_radius_km CHECK", sql);
        foreach (var forbidden in new[] { "DROP ", "DEFAULT ", "UPDATE nearfix", "DELETE FROM nearfix", "GRANT ", "REVOKE ", "POLICY", "ROW LEVEL SECURITY", "ALTER ROLE" })
            Assert.DoesNotContain(forbidden, sql);
        Assert.Equal(2, Migration().DownOperations.Count);
        Assert.Equal("ck_providers_service_radius_km", Assert.Single(Migration().DownOperations.OfType<DropCheckConstraintOperation>()).Name);
        Assert.Equal("service_radius_km", Assert.Single(Migration().DownOperations.OfType<DropColumnOperation>()).Name);
    }

    [Fact]
    public async Task ExistingRowsRemainUnconfiguredAndRangeCheckRejectsInvalidValuesInSqliteAnalogue()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        async Task Execute(string sql)
        {
            using var command = connection.CreateCommand(); command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        await Execute("CREATE TABLE providers (provider_id TEXT PRIMARY KEY, display_name TEXT NOT NULL); INSERT INTO providers VALUES ('one','Existing One'), ('two','Existing Two');");
        var check = Assert.Single(Migration().UpOperations.OfType<AddCheckConstraintOperation>());
        // SQLite cannot ADD CONSTRAINT separately; attach the same check to the added column.
        await Execute($"ALTER TABLE providers ADD COLUMN service_radius_km INTEGER CONSTRAINT {check.Name} CHECK ({check.Sql});");
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT provider_id,display_name,service_radius_km FROM providers ORDER BY provider_id";
            using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync()); Assert.Equal("one", reader.GetString(0)); Assert.Equal("Existing One", reader.GetString(1)); Assert.True(reader.IsDBNull(2));
            Assert.True(await reader.ReadAsync()); Assert.Equal("two", reader.GetString(0)); Assert.Equal("Existing Two", reader.GetString(1)); Assert.True(reader.IsDBNull(2));
            Assert.False(await reader.ReadAsync());
        }
        foreach (var value in new[] { "NULL", "1", "100", "30" })
            await Execute($"UPDATE providers SET service_radius_km = {value} WHERE provider_id = 'one'");
        foreach (var value in new[] { "-1", "0", "101" })
            await Assert.ThrowsAsync<SqliteException>(() => Execute($"UPDATE providers SET service_radius_km = {value} WHERE provider_id = 'one'"));
    }
}
