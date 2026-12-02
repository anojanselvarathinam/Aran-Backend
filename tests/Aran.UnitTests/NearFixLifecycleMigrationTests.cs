using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

public sealed class NearFixLifecycleMigrationTests
{
    [Fact]
    public void FollowOnMigrationPreservesExistingJobsAndRequiresCustomerApproval()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        const string previous = "20261129231339_AddNearFixJobs";
        const string current = "20261130032354_IntegrateNearFixJobs";
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[current], db.Database.ProviderName!);
        Assert.DoesNotContain(migration.UpOperations, x => x is DropTableOperation
            or DeleteDataOperation or UpdateDataOperation);
        Assert.Equal(new[] { "start_work_request_history", "start_work_requests", "transport_settings" },
            migration.UpOperations.OfType<CreateTableOperation>().Select(x => x.Name).Order().ToArray());
        var bookingType = Assert.Single(migration.UpOperations.OfType<AddColumnOperation>(),
            x => x.Name == "booking_type");
        Assert.Equal("Legacy", bookingType.DefaultValue);
        var script = db.GetService<IMigrator>().GenerateScript(previous, current);
        Assert.Contains("booking_type DROP DEFAULT", script);
        Assert.Contains("Job start requires customer-approved request", script);
        Assert.Contains("Cancelled job requires cancelled booking", script);
        Assert.Contains("ux_start_work_requests_active_job", script);
        Assert.Contains("trg_start_work_history_append_only", script);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", script);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(db);
    }
}
