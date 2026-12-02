using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

// Offline SQL/model inspection. These tests do not claim to execute PostgreSQL
// row locking, triggers or RLS. Shared Supabase is never used by this test suite.
public sealed class NearFixJobMigrationTests
{
    private const string Previous = "20261128200713_AddNearFixBookings";
    private const string Current = "20261129231339_AddNearFixJobs";

    [Fact]
    public void MigrationAddsOnlyJobsAndReplacesBookingReservationIndex()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[Current], db.Database.ProviderName!);
        Assert.Equal(new[] { "job_status_history", "jobs" }, migration.UpOperations
            .OfType<CreateTableOperation>().Select(x => x.Name).Order().ToArray());
        Assert.DoesNotContain(migration.UpOperations, x => x is DropTableOperation or DropColumnOperation
            or DeleteDataOperation or UpdateDataOperation);
        Assert.Equal("ux_bookings_one_active_provider", Assert.Single(migration.UpOperations.OfType<DropIndexOperation>()).Name);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db);
        var job = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Job))!;
        Assert.True(job.FindProperty(nameof(Job.Status))!.IsConcurrencyToken);
        Assert.Contains(job.GetIndexes(), x => x.IsUnique && x.GetDatabaseName() == "ux_jobs_booking");
        var active = Assert.Single(job.GetIndexes(), x => x.GetDatabaseName() == "ux_jobs_one_active_provider");
        Assert.True(active.IsUnique);
        Assert.Equal("status IN ('Pending','InProgress','AwaitingConfirmation','Disputed')", active.GetFilter());
        Assert.All(job.GetForeignKeys(), x => Assert.Equal(DeleteBehavior.Restrict, x.DeleteBehavior));
    }

    [Fact]
    public void ForwardSqlAdoptsReservationsAndEnforcesPrivateAccessAndDurableHistory()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var script = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.Contains("LOCK TABLE nearfix.providers, nearfix.bookings", script);
        Assert.Contains("FROM nearfix.bookings WHERE status = 'Accepted'", script);
        Assert.Contains("CREATE UNIQUE INDEX ux_jobs_one_active_provider", script);
        Assert.Contains("CREATE UNIQUE INDEX ux_jobs_booking", script);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", script);
        Assert.Contains("REVOKE ALL PRIVILEGES", script);
        Assert.Contains("has_any_column_privilege", script);
        Assert.Contains("pg_has_role(client_name, oid, 'SET')", script);
        Assert.Contains("BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_status_history", script);
        Assert.Contains("DEFERRABLE INITIALLY DEFERRED", script);
        Assert.Contains("Every job transition requires matching durable history", script);
        Assert.Contains("Booking acceptance requires an atomic job reservation", script);
        Assert.DoesNotContain("DROP TABLE", script);
        Assert.DoesNotContain("UPDATE public.", script);
        Assert.DoesNotContain("DELETE FROM", script);
    }

    [Fact]
    public void DownRefusesJobDataLossAndRestoresOriginalBookingConstraint()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var script = db.GetService<IMigrator>().GenerateScript(Current, Previous);
        Assert.Contains("Refusing to destroy Jobs or history", script);
        Assert.True(script.IndexOf("Refusing to destroy Jobs or history", StringComparison.Ordinal)
            < script.IndexOf("DROP TABLE nearfix.job_status_history", StringComparison.Ordinal));
        Assert.Contains("CREATE UNIQUE INDEX ux_bookings_one_active_provider", script);
        Assert.DoesNotContain("DROP TABLE nearfix.bookings", script);
        Assert.DoesNotContain("CASCADE", script);
    }
}
