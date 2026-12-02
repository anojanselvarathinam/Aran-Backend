using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Migrations;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Xunit;

namespace Aran.UnitTests;

// Offline SQL/model contracts, not PostgreSQL enforcement tests.
public sealed class ProviderServicesMigrationTests
{
    private const string Previous = "20261127233441_AddCommonBackendWithSecurity";
    private const string Current = "20261128155037_AddNearFixProviderServices";
    private static AddNearFixProviderServices Migration() => new() { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };

    [Fact]
    public void MigrationOnlyAddsTwoTablesAndFourIndexesAndSnapshotMatches()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        Assert.True(string.IsNullOrEmpty(db.Database.GetConnectionString()));
        var assembly = db.GetService<IMigrationsAssembly>();
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var before = initializer.Initialize(assembly.CreateMigration(assembly.Migrations[Previous], db.Database.ProviderName!).TargetModel, designTime: true);
        var model = db.GetService<IDesignTimeModel>().Model;
        var differ = db.GetService<IMigrationsModelDiffer>();
        var historical = initializer.Initialize(Migration().TargetModel, designTime: true);
        var expected = differ.GetDifferences(before.GetRelationalModel(), historical.GetRelationalModel());
        Assert.Equal(6, expected.Count);
        Assert.Equal(2, expected.OfType<CreateTableOperation>().Count());
        Assert.Equal(4, expected.OfType<CreateIndexOperation>().Count());
        var generator = db.GetService<IMigrationsSqlGenerator>();
        var actual = Migration().UpOperations.Where(x => x is not SqlOperation).ToArray();
        foreach (var table in expected.Concat(actual).OfType<CreateTableOperation>())
        {
            table.Columns.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            table.CheckConstraints.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            table.ForeignKeys.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        }
        Assert.Equal(generator.Generate(expected, historical).Select(x => x.CommandText),
            generator.Generate(actual, historical).Select(x => x.CommandText));
        var snapshot = initializer.Initialize(assembly.ModelSnapshot!.Model, designTime: true);
        GuestPendingSchemaAssertions.AssertOnlyGuestChanges(differ.GetDifferences(snapshot.GetRelationalModel(), model.GetRelationalModel()));
    }

    [Fact]
    public void DurableCompositeKeyAndRestrictiveForeignKeysPreserveHistory()
    {
        var tables = Migration().UpOperations.OfType<CreateTableOperation>().ToArray();
        Assert.All(tables, x => Assert.Equal("nearfix", x.Schema));
        var registration = Assert.Single(tables, x => x.Name == "provider_services");
        Assert.Equal(new[] { "provider_id", "service_id" }, registration.PrimaryKey!.Columns);
        Assert.Equal(2, registration.ForeignKeys.Count);
        Assert.Equal(3, tables.SelectMany(x => x.ForeignKeys).Count());
        Assert.All(tables.SelectMany(x => x.ForeignKeys), fk => Assert.Equal(ReferentialAction.Restrict, fk.OnDelete));
        Assert.All(tables, x => Assert.Contains(x.Columns, c => c.Name == "is_active" && c.ClrType == typeof(bool)));
        Assert.All(tables, x => Assert.Contains(x.CheckConstraints, c => c.Sql == "updated_at >= created_at"));
        var service = Assert.Single(tables, x => x.Name == "services");
        Assert.Equal(150, service.Columns.Single(x => x.Name == "name").MaxLength);
        Assert.Equal(2000, service.Columns.Single(x => x.Name == "description").MaxLength);
        Assert.DoesNotContain(Migration().UpOperations.OfType<CreateIndexOperation>(), x => x.IsUnique);
    }

    [Fact]
    public void GeneratedSqlIsTransactionalAndRestrictsOnlyNewTables()
    {
        using var db = new AranDbContextFactory().CreateDbContext([]);
        var sql = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Contains("COMMIT;", sql);
        Assert.Contains("ENABLE ROW LEVEL SECURITY", sql);
        Assert.Contains("ARRAY['services', 'provider_services']", sql);
        Assert.Contains("REVOKE ALL PRIVILEGES", sql);
        Assert.Contains("has_any_column_privilege", sql);
        Assert.Contains("'MAINTAIN'", sql);
        Assert.Contains("pg_has_role(client_name, oid, 'SET')", sql);
        Assert.Contains(Previous, sql);
        Assert.DoesNotContain("DROP TABLE", sql);
        Assert.DoesNotContain("ALTER DEFAULT PRIVILEGES", sql);
        Assert.DoesNotContain("ALTER ROLE", sql);
        Assert.DoesNotContain("CREATE POLICY", sql);
        var down = Migration().DownOperations.OfType<DropTableOperation>().ToArray();
        Assert.Equal(new[] { "provider_services", "services" }, down.Select(x => x.Name));
    }

    [Theory]
    [InlineData("23505", 409)]
    [InlineData("23503", 409)]
    [InlineData("40001", 409)]
    [InlineData("40P01", 409)]
    [InlineData("42P01", 503)]
    public void PostgreSqlFailuresHaveSafeModuleLocalHttpResponses(string state, int status)
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var context = new ExceptionContext(action, [])
        { Exception = new DbUpdateException("sensitive details", new PostgresException("private detail", "ERROR", "ERROR", state)) };
        new ServiceCatalogExceptionAttribute().OnException(context);
        Assert.True(context.ExceptionHandled);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(status, result.StatusCode);
        Assert.DoesNotContain("private", Assert.IsType<ProblemDetails>(result.Value).Title!);
    }
}
