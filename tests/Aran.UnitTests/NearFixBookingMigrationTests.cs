using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Data.Sqlite;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

// Offline migration inspection only. This does not execute PostgreSQL RLS or locks.
public sealed class NearFixBookingMigrationTests
{
    private const string Previous = "20261128190230_AddNearFixProviderAvailability";
    private const string Current = "20261128200713_AddNearFixBookings";

    [Fact]
    public void MigrationIsAdditiveAndModelSnapshotIsCurrent()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var assembly = db.GetService<IMigrationsAssembly>();
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var before = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel, designTime: true);
        var after = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Current], db.Database.ProviderName!).TargetModel, designTime: true);
        var differ = db.GetService<IMigrationsModelDiffer>();
        var delta = differ.GetDifferences(before.GetRelationalModel(), after.GetRelationalModel());
        Assert.Equal(new[] { "booking_messages", "booking_status_history", "bookings" },
            delta.OfType<CreateTableOperation>().Select(x => x.Name).OrderBy(x => x).ToArray());
        Assert.Equal(9, delta.OfType<CreateIndexOperation>().Count());
        Assert.DoesNotContain(delta, x => x is DropTableOperation or DropColumnOperation or DeleteDataOperation or UpdateDataOperation);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db);
        var snapshot = initializer.Initialize(assembly.ModelSnapshot!.Model, designTime: true);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(differ.GetDifferences(snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
    }

    [Fact]
    public void ScriptHasSingleActiveBookingAndPrivateTableProtections()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var script = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.Contains("CREATE UNIQUE INDEX ux_bookings_one_active_provider", script);
        Assert.Contains("status = 'Accepted'", script);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", script);
        Assert.Contains("REVOKE ALL PRIVILEGES", script);
        Assert.Contains("has_any_column_privilege", script);
        Assert.Contains("Deploy prerequisite NearFix migrations", script);
        Assert.DoesNotContain("DROP TABLE", script);
    }

    [Fact]
    public async Task MissingBookingTableKeepsProviderJobStateUnknown()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(connection).Options);
        var state = await new BookingJobState(db).ReadAsync(Guid.NewGuid());
        Assert.False(state.IsKnown);
        Assert.Null(state.ActiveJobId);
    }
}
