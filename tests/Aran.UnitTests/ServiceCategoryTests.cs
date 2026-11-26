using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace Aran.UnitTests;

// Isolated MVC/SQLite tests: no application startup, configuration files, secrets,
// or external database. SQLite's test collation is not PostgreSQL ICU validation.
public sealed class ServiceCategoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly DbContextOptions<AranDbContext> _options;
    private const string Route = "/api/nearfix/service-categories";
    private readonly ITestOutputHelper _output;

    public ServiceCategoryTests(ITestOutputHelper output)
    {
        _output = output;
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
        }

        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection));
                services.AddControllers().AddApplicationPart(typeof(ServiceCategoriesController).Assembly);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
        _client = _host.GetTestClient();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Plumbing", true)]
    public void NameValidation(string? name, bool expected)
    {
        var request = new SaveServiceCategoryRequest { Name = name! };
        Assert.Equal(expected, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Theory]
    [InlineData(150, true)]
    [InlineData(151, false)]
    public void NameLengthValidation(int length, bool expected)
    {
        var request = new SaveServiceCategoryRequest { Name = new string('a', length) };
        Assert.Equal(expected, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void StatusMustBeExplicit(bool? value, bool expected)
    {
        var request = new SetServiceCategoryStatusRequest { IsActive = value };
        Assert.Equal(expected, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Fact]
    public async Task PublicListReturnsOnlyActiveDtos()
    {
        var active = await Seed("Plumbing", true);
        await Seed("Electrical", false);
        var categories = await _client.GetFromJsonAsync<List<ServiceCategoryResponse>>(Route);
        Assert.Equal(active.CategoryId, Assert.Single(categories!).CategoryId);
    }

    [Fact]
    public async Task PublicGetReturnsActiveCategory()
    {
        var active = await Seed("Plumbing", true);
        var category = await _client.GetFromJsonAsync<ServiceCategoryResponse>($"{Route}/{active.CategoryId}");
        Assert.Equal(active.CategoryId, category!.CategoryId);
    }

    [Fact]
    public async Task UnknownCategoryReturns404()
    {
        var response = await _client.GetAsync($"{Route}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task InactiveCategoryReturns404()
    {
        var inactive = await Seed("Electrical", false);
        var response = await _client.GetAsync($"{Route}/{inactive.CategoryId}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "")]
    [InlineData("PUT", "/00000000-0000-0000-0000-000000000001")]
    [InlineData("PATCH", "/00000000-0000-0000-0000-000000000001/status")]
    public async Task WritesRemainBlocked(string method, string suffix)
    {
        var original = await Seed("Existing", true);
        using var request = new HttpRequestMessage(new HttpMethod(method), Route + suffix)
        {
            Content = JsonContent.Create(new { name = "New", isActive = false })
        };
        // Untrusted headers must never grant administrator access.
        request.Headers.Add("X-Role", "Admin");
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var db = new AranDbContext(_options);
        var remaining = await db.ServiceCategories.SingleAsync();
        Assert.Equal(original.CategoryId, remaining.CategoryId);
        Assert.Equal("Existing", remaining.Name);
        Assert.True(remaining.IsActive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/00000000-0000-0000-0000-000000000001")]
    public async Task InactiveManagementRemainsBlocked(string suffix)
    {
        var response = await _client.GetAsync(Route + suffix + "?includeInactive=true");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("plumbing")]
    [InlineData("PLUMBING")]
    public async Task DuplicatePrecheckUsesDatabaseCollation(string name)
    {
        await Seed("Plumbing", false);
        using var db = new AranDbContext(_options);
        // Direct action invocation tests dormant business logic, not HTTP authorization.
        var controller = new ServiceCategoriesController(db);
        var result = await controller.Create(new SaveServiceCategoryRequest { Name = name }, default);
        Assert.Equal(409, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.Equal(1, await db.ServiceCategories.CountAsync());
    }

    [Theory]
    [InlineData("ux_service_categories_name", 409)]
    [InlineData("other_constraint", 503)]
    public void PostgreSqlConflictDoesNotExposeDetails(string constraint, int expectedStatus)
    {
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        {
            Exception = new DbUpdateException("private database details",
                new PostgresException("private database details", "ERROR", "ERROR", "23505",
                    detail: "private row data", constraintName: constraint))
        };
        new ServiceCategoryDatabaseExceptionAttribute().OnException(context);
        Assert.True(context.ExceptionHandled);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(expectedStatus, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Null(problem.Detail);
        Assert.DoesNotContain("private", problem.Title!);
    }

    [Fact]
    public void PostgreSqlModelContainsNearFixProviderObjectsAndAdditiveMigration()
    {
        // Provider-only SQL generation never opens a connection or applies DDL.
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql().Options);
        var entities = db.Model.GetEntityTypes().ToDictionary(entity => entity.ClrType.Name);
        Assert.Equal(new[] { "AuditLog", "Notification", "Provider", "ProviderCategory", "Role", "ServiceCategory", "User", "UserCredential", "UserProfile", "UserRole" },
            entities.Keys.OrderBy(name => name).ToArray());

        var categories = entities[nameof(ServiceCategory)];
        Assert.Equal("service_categories", categories.GetTableName());
        Assert.Equal("nearfix", categories.GetSchema());
        Assert.Equal(6, categories.GetProperties().Count());
        Assert.True(Assert.Single(categories.GetIndexes()).IsUnique);

        var providers = entities[nameof(Provider)];
        Assert.Equal("providers", providers.GetTableName());
        Assert.Equal("nearfix", providers.GetSchema());
        Assert.True(Assert.Single(providers.GetIndexes()).IsUnique);
        var designProviders = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Provider));
        Assert.Equal(5, designProviders!.GetCheckConstraints().Count());

        var providerCategories = entities[nameof(ProviderCategory)];
        Assert.Equal("provider_categories", providerCategories.GetTableName());
        Assert.Equal("nearfix", providerCategories.GetSchema());
        Assert.Equal(2, providerCategories.FindPrimaryKey()!.Properties.Count);
        Assert.Contains(providerCategories.GetIndexes(), index =>
            index.Properties.Single().Name == nameof(ProviderCategory.CategoryId));

        const string migration = "20261121214713_InitialNearFixServiceCategories";
        const string providerMigration = "20261123041237_AddNearFixProviders";
        var migrator = db.GetService<IMigrator>();
        var sql = migrator.GenerateScript("0", migration);
        var rollback = migrator.GenerateScript(migration, "0");
        var providerSql = migrator.GenerateScript(migration, providerMigration);
        // Authentication, audit and notification persistence have no EF migrations yet. Require
        // exactly their expected additions, with no NearFix changes or destructive operations.
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!;
        var snapshotModel = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot.Model);
        var changes = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshotModel.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.Equal(new[] { "audit_logs", "notifications", "roles", "user_credentials", "user_profiles", "user_roles", "users" },
            changes.OfType<CreateTableOperation>().Select(table => table.Name).OrderBy(name => name).ToArray());
        Assert.Equal(new[] { "IX_user_roles_role_id", "ix_audit_logs_actor_history", "ix_audit_logs_entity_history",
                "ix_audit_logs_history", "ix_audit_logs_module_history", "ix_notifications_user_history", "ix_notifications_user_unread_history",
                "ux_roles_role_code", "ux_users_normalized_login_identifier" },
            changes.OfType<CreateIndexOperation>().Select(index => index.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(17, changes.Count); // Seven tables, nine indexes, one schema.
        var tables = changes.OfType<CreateTableOperation>().ToDictionary(table => table.Name);
        var authenticationColumns = new Dictionary<string, string[]>
        {
            ["users"] = ["user_id", "login_identifier", "normalized_login_identifier", "account_status", "created_at", "updated_at", "last_login_at"],
            ["roles"] = ["role_id", "role_code", "scope", "description"],
            ["user_credentials"] = ["user_id", "password_hash", "password_changed_at", "created_at"],
            ["user_profiles"] = ["user_id", "display_name", "profile_image_url", "created_at", "updated_at"],
            ["user_roles"] = ["user_id", "role_id", "assigned_at"]
        };
        foreach (var (tableName, columns) in authenticationColumns)
        {
            var table = tables[tableName];
            Assert.Equal(columns.OrderBy(name => name), table.Columns.Select(column => column.Name).OrderBy(name => name));
            Assert.Equal(tableName == "roles" ? new[] { "role_id" }
                : tableName == "user_roles" ? new[] { "user_id", "role_id" } : new[] { "user_id" }, table.PrimaryKey!.Columns);
        }
        Assert.Equal(new[] { "ck_user_credentials_password_hash_non_empty", "ck_user_profiles_display_name_non_empty",
                "ck_users_login_identifier_non_empty", "ck_users_normalized_login_identifier_non_empty",
                "roles_valid_role_scope", "users_valid_account_status" },
            tables.Values.Where(table => authenticationColumns.ContainsKey(table.Name)).SelectMany(table => table.CheckConstraints)
                .Select(check => check.Name).OrderBy(name => name, StringComparer.Ordinal));
        var authenticationForeignKeys = tables.Values.Where(table => authenticationColumns.ContainsKey(table.Name))
            .SelectMany(table => table.ForeignKeys).ToArray();
        Assert.Equal(4, authenticationForeignKeys.Length);
        Assert.All(authenticationForeignKeys, foreignKey =>
        {
            Assert.Equal("public", foreignKey.PrincipalSchema);
            Assert.Equal(foreignKey.Table == "user_roles" && foreignKey.Columns.Single() == "role_id" ? "roles" : "users",
                foreignKey.PrincipalTable);
            Assert.Equal(foreignKey.Columns, foreignKey.PrincipalColumns);
            Assert.Equal(foreignKey.PrincipalTable == "roles" ? ReferentialAction.Restrict : ReferentialAction.Cascade, foreignKey.OnDelete);
        });

        var audit = tables["audit_logs"];
        Assert.Equal("pk_audit_logs", audit.PrimaryKey!.Name);
        Assert.Equal(new[] { "audit_id" }, audit.PrimaryKey.Columns);
        Assert.Empty(audit.ForeignKeys); // Deleting actors/entities cannot erase history.
        Assert.Equal(new (string Name, string? Type, bool Nullable)[]
        {
            ("action", "character varying(32)", false), ("actor_user_id", "uuid", true), ("audit_id", "uuid", false),
            ("created_at", "timestamp with time zone", false), ("entity_id", "uuid", true),
            ("entity_type", "character varying(64)", false), ("module", "character varying(32)", false),
            ("new_values", "jsonb", true), ("old_values", "jsonb", true)
        }, audit.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
            .Select(column => (column.Name, column.ColumnType, column.IsNullable)));
        Assert.Equal("CURRENT_TIMESTAMP", audit.Columns.Single(column => column.Name == "created_at").DefaultValueSql);
        Assert.Equal(new[] { "ck_audit_logs_action", "ck_audit_logs_entity_type", "ck_audit_logs_module" },
            audit.CheckConstraints.Select(check => check.Name).OrderBy(name => name, StringComparer.Ordinal));
        var notifications = tables["notifications"];
        Assert.Equal("pk_notifications", notifications.PrimaryKey!.Name);
        Assert.Equal(new[] { "notification_id" }, notifications.PrimaryKey.Columns);
        Assert.Equal(new (string Name, string? Type, bool Nullable)[]
        {
            ("created_at", "timestamp with time zone", false), ("is_read", "boolean", false),
            ("message", "character varying(500)", false), ("module", "character varying(32)", false),
            ("notification_id", "uuid", false), ("notification_type", "character varying(64)", false),
            ("read_at", "timestamp with time zone", true), ("reference_id", "uuid", true),
            ("title", "character varying(150)", false), ("user_id", "uuid", false)
        }, notifications.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
            .Select(column => (column.Name, column.ColumnType, column.IsNullable)));
        Assert.Equal(false, notifications.Columns.Single(column => column.Name == "is_read").DefaultValue);
        Assert.Equal("CURRENT_TIMESTAMP", notifications.Columns.Single(column => column.Name == "created_at").DefaultValueSql);
        var recipientForeignKey = Assert.Single(notifications.ForeignKeys);
        Assert.Equal("fk_notifications_users_user_id", recipientForeignKey.Name);
        Assert.Equal("public", recipientForeignKey.PrincipalSchema);
        Assert.Equal("users", recipientForeignKey.PrincipalTable);
        Assert.Equal(new[] { "user_id" }, recipientForeignKey.Columns);
        Assert.Equal(new[] { "user_id" }, recipientForeignKey.PrincipalColumns);
        Assert.Equal(ReferentialAction.Cascade, recipientForeignKey.OnDelete);
        Assert.Equal(new[] { "ck_notifications_message_non_empty", "ck_notifications_read_state",
                "ck_notifications_title_non_empty", "ck_notifications_type_module" },
            notifications.CheckConstraints.Select(check => check.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("(is_read = TRUE AND read_at IS NOT NULL) OR (is_read = FALSE AND read_at IS NULL)",
            notifications.CheckConstraints.Single(check => check.Name == "ck_notifications_read_state").Sql);
        var expectedIndexes = new Dictionary<string, (string Table, string[] Columns, bool Unique)>
        {
            ["IX_user_roles_role_id"] = ("user_roles", ["role_id"], false),
            ["ux_roles_role_code"] = ("roles", ["role_code"], true),
            ["ux_users_normalized_login_identifier"] = ("users", ["normalized_login_identifier"], true),
            ["ix_audit_logs_history"] = ("audit_logs", ["created_at", "audit_id"], false),
            ["ix_audit_logs_actor_history"] = ("audit_logs", ["actor_user_id", "created_at", "audit_id"], false),
            ["ix_audit_logs_module_history"] = ("audit_logs", ["module", "created_at", "audit_id"], false),
            ["ix_audit_logs_entity_history"] = ("audit_logs", ["entity_type", "entity_id", "created_at", "audit_id"], false),
            ["ix_notifications_user_history"] = ("notifications", ["user_id", "created_at", "notification_id"], false),
            ["ix_notifications_user_unread_history"] = ("notifications", ["user_id", "is_read", "created_at", "notification_id"], false)
        };
        Assert.All(changes.OfType<CreateIndexOperation>(), index =>
        {
            var expected = expectedIndexes[index.Name];
            Assert.Equal(expected.Table, index.Table);
            Assert.Equal(expected.Columns, index.Columns);
            Assert.Equal(expected.Unique, index.IsUnique);
        });
        Assert.Equal(new[] { false, true, true }, changes.OfType<CreateIndexOperation>()
            .Single(index => index.Name == "ix_notifications_user_history").IsDescending);
        Assert.Equal(new[] { false, false, true, true }, changes.OfType<CreateIndexOperation>()
            .Single(index => index.Name == "ix_notifications_user_unread_history").IsDescending);
        Assert.Equal("public", Assert.Single(changes.OfType<EnsureSchemaOperation>()).Name);
        Assert.All(changes, change =>
        {
            Assert.True(change is CreateTableOperation or CreateIndexOperation or EnsureSchemaOperation);
            Assert.Equal("public", change switch
            {
                CreateTableOperation table => table.Schema,
                CreateIndexOperation index => index.Schema,
                EnsureSchemaOperation schema => schema.Name,
                _ => null
            });
        });
        Assert.Contains("CREATE COLLATION nearfix.nearfix_service_category_name_ci", sql);
        Assert.DoesNotContain("CREATE COLLATION IF NOT EXISTS", sql);
        Assert.Contains("COLLATE nearfix.nearfix_service_category_name_ci", sql);
        Assert.Contains("und-u-ks-level2", sql);
        Assert.Contains("CREATE TABLE nearfix.service_categories", sql);
        Assert.Equal(2, sql.Split("CREATE TABLE").Length - 1); // Entity and EF history.
        Assert.Contains("CREATE UNIQUE INDEX ux_service_categories_name", sql);
        Assert.DoesNotContain("ALTER TABLE", sql);
        Assert.DoesNotContain("DROP TABLE", sql);
        Assert.Contains("DROP TABLE nearfix.service_categories;", rollback);
        Assert.Contains("DROP COLLATION nearfix.nearfix_service_category_name_ci RESTRICT;", rollback);
        Assert.True(rollback.IndexOf("DROP TABLE", StringComparison.Ordinal)
            < rollback.IndexOf("DROP COLLATION", StringComparison.Ordinal));
        Assert.DoesNotContain("CASCADE", rollback);
        Assert.DoesNotContain("DROP SCHEMA", rollback);
        Assert.Contains("CREATE TABLE nearfix.providers", providerSql);
        Assert.Contains("CREATE TABLE nearfix.provider_categories", providerSql);
        Assert.DoesNotContain("DROP TABLE nearfix.service_categories", providerSql);
        Assert.DoesNotContain("ALTER TABLE nearfix.service_categories", providerSql);
        _output.WriteLine("UP SQL:\n" + sql);
        _output.WriteLine("DOWN SQL:\n" + rollback);
        _output.WriteLine("PROVIDER MIGRATION SQL:\n" + providerSql);
    }

    [Fact]
    public void WrappedConnectionFailureReturnsSafe503()
    {
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        {
            Exception = new InvalidOperationException("private wrapper details",
                new NpgsqlException("private connection details"))
        };
        new ServiceCategoryDatabaseExceptionAttribute().OnException(context);
        Assert.True(context.ExceptionHandled);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(503, result.StatusCode);
        Assert.Null(Assert.IsType<ProblemDetails>(result.Value).Detail);
    }

    private async Task<ServiceCategory> Seed(string name, bool active)
    {
        using var db = new AranDbContext(_options);
        var category = new ServiceCategory { CategoryId = Guid.NewGuid(), Name = name, IsActive = active };
        db.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _connection.Dispose();
    }
}
