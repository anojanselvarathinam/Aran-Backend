using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Aran.UnitTests;

[Trait("Category", "OfflineMigration")]
public sealed class SosMigrationTests
{
    private const string Previous = "20261202164325_AddGuestAndProviderIdentityPersistence";
    private const string Current = "20261203214332_AddSosAuditEntityTypes";

    [Fact]
    public void SosSnapshotMatchesCurrentModelAndMigrationIsAdditive()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        GuestPendingSchemaAssertions.AssertSnapshotMatches(db);
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations["20261203212203_AddRescueLinkSos"], db.Database.ProviderName!);
        var tables = migration.UpOperations.OfType<CreateTableOperation>().Select(x => x.Name).Order().ToArray();
        Assert.Equal(new[] { "emergency_contacts", "sos_alert_recipients", "sos_request_history", "sos_requests" }, tables);
        Assert.DoesNotContain(migration.UpOperations, x => x is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        var sos = migration.UpOperations.OfType<CreateTableOperation>().Single(x => x.Name == "sos_requests");
        Assert.Contains(sos.CheckConstraints, x => x.Name == "sos_single_owner");
        Assert.Contains(sos.CheckConstraints, x => x.Name == "sos_coordinate_pair");
        Assert.Contains(migration.UpOperations.OfType<CreateIndexOperation>(), x => x.IsUnique && x.Name.Contains("client_request_id", StringComparison.Ordinal));
    }

    [Fact]
    public void GeneratedPendingSqlAddsSensitiveTablesAndRlsWithoutApplyingIt()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.Contains("ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY", sql);
        Assert.Contains("REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC", sql);
        foreach (var table in new[] { "emergency_contacts", "sos_requests", "sos_request_history", "sos_alert_recipients" }) Assert.Contains($"'{table}'", sql);
        Assert.Contains("trg_sos_request_identity", sql);
        Assert.Contains("trg_sos_history_immutable", sql);
        Assert.Contains("demonstration_sms_status", sql);
        Assert.DoesNotContain("DROP TABLE", sql);
        Assert.DoesNotContain("DELETE FROM", sql);
        Assert.Contains("SosRequest", sql);
        Assert.Contains("EmergencyContact", sql);
        Assert.Equal(3, sql.Split("START TRANSACTION;").Length - 1);
        Assert.Equal(3, sql.Split("COMMIT;").Length - 1);
    }
}
