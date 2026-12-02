using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Migrations;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

// Offline PostgreSQL SQL/model review plus SQLite constraint analogue.
public sealed class ProviderAvailabilityMigrationTests
{
    private const string Previous = "20261128175124_AddNearFixProviderServiceCoverage";
    private const string Current = "20261128190230_AddNearFixProviderAvailability";
    private static AddNearFixProviderAvailability Migration() => new() { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };

    [Fact]
    public void AdditiveModelDeltaMatchesMigrationAndSnapshot()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        Assert.True(string.IsNullOrEmpty(db.Database.GetConnectionString()));
        var assembly = db.GetService<IMigrationsAssembly>();
        var init = db.GetService<IModelRuntimeInitializer>();
        var before = init.Initialize(assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel, designTime: true);
        var model = init.Initialize(assembly.CreateMigration(assembly.Migrations[Current], db.Database.ProviderName!).TargetModel, designTime: true);
        var diff = db.GetService<IMigrationsModelDiffer>();
        var operations = diff.GetDifferences(before.GetRelationalModel(), model.GetRelationalModel());
        Assert.Equal(3, operations.OfType<AddColumnOperation>().Count());
        Assert.Equal(3, operations.OfType<CreateTableOperation>().Count());
        Assert.Equal(2, operations.OfType<AddCheckConstraintOperation>().Count());
        Assert.Equal(3, operations.OfType<CreateIndexOperation>().Count());
        Assert.DoesNotContain(operations, x => x is DropTableOperation or DropColumnOperation or DeleteDataOperation or UpdateDataOperation);
        Assert.All(operations.OfType<AddColumnOperation>(), x =>
        { Assert.Equal("providers", x.Table); Assert.Equal("nearfix", x.Schema); Assert.True(x.IsNullable); Assert.Null(x.DefaultValue); });
        var actual = Migration().UpOperations.Where(x => x is not SqlOperation).ToArray();
        Assert.Equal(operations.Count, actual.Length);
        var snapshot = init.Initialize(assembly.ModelSnapshot!.Model, designTime: true);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(diff.GetDifferences(snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db);
    }

    [Fact]
    public void ScriptPreservesLegacyRowsAndDeniesDirectClientAccessToNewTables()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.StartsWith("START TRANSACTION;", sql); Assert.Contains("COMMIT;", sql);
        Assert.Contains("ADD offline_since_utc timestamp with time zone", sql);
        Assert.Contains("ADD inactivity_cycle_id uuid", sql);
        Assert.Contains("ADD deactivation_reason character varying(32)", sql);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", sql);
        Assert.Contains("REVOKE ALL PRIVILEGES", sql);
        Assert.Contains("ARRAY['SELECT','INSERT','UPDATE','DELETE'", sql);
        Assert.Contains("has_any_column_privilege", sql);
        Assert.Contains(Previous, sql);
        Assert.DoesNotContain("UPDATE nearfix.providers", sql);
        Assert.DoesNotContain("DELETE FROM nearfix.providers", sql);
        Assert.DoesNotContain("ALTER TABLE nearfix.providers ENABLE ROW LEVEL SECURITY", sql);
        var down = Migration().DownOperations;
        Assert.Equal(3, down.OfType<DropTableOperation>().Count());
        Assert.Equal(3, down.OfType<DropColumnOperation>().Count());
        Assert.Equal(2, down.OfType<DropCheckConstraintOperation>().Count());
    }

    [Fact]
    public async Task LegacyProviderRemainsUntimedAndConstraintsRejectInvalidLifecycleRowsInSqlite()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open(); SqliteTestCompatibility.Register(connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using var db = new AranDbContext(options);
        db.Database.EnsureCreated();
        db.Providers.Add(new Provider { ProviderId = Guid.NewGuid(), UserId = Guid.NewGuid(), DisplayName = "Legacy",
            VerificationStatus = ProviderVerificationStatus.Verified, IsAvailable = false });
        await db.SaveChangesAsync();
        var legacy = await db.Providers.AsNoTracking().SingleAsync();
        Assert.Null(legacy.OfflineSinceUtc); Assert.Null(legacy.InactivityCycleId); Assert.Null(legacy.DeactivationReason);
        await Assert.ThrowsAsync<SqliteException>(() => db.Providers.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsAvailable, true)
            .SetProperty(x => x.OfflineSinceUtc, DateTime.UtcNow).SetProperty(x => x.InactivityCycleId, Guid.NewGuid())));
        await Assert.ThrowsAsync<SqliteException>(() => db.Providers.ExecuteUpdateAsync(s => s.SetProperty(x => x.DeactivationReason, "Inactivity")));
    }
}
