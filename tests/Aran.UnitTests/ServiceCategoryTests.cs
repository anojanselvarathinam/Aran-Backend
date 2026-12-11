using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
        }

        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands));
                services.AddAuthentication(TestAdminAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAdminAuthHandler>(TestAdminAuthHandler.SchemeName, null);
                services.AddAuthorization(options => options.AddPolicy("SharedAdmin", policy =>
                    policy.RequireAuthenticatedUser().RequireRole("admin")));
                services.AddControllers().AddApplicationPart(typeof(ServiceCategoriesController).Assembly);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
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
    public async Task WritesRequireAdministrator(string method, string suffix)
    {
        var original = await Seed("Existing", true);
        using var request = new HttpRequestMessage(new HttpMethod(method), Route + suffix)
        {
            Content = JsonContent.Create(new { name = "New", isActive = false })
        };
        // Untrusted headers must never grant administrator access.
        request.Headers.Add("X-Role", "Admin");
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var db = new AranDbContext(_options);
        var remaining = await db.ServiceCategories.SingleAsync();
        Assert.Equal(original.CategoryId, remaining.CategoryId);
        Assert.Equal("Existing", remaining.Name);
        Assert.True(remaining.IsActive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/00000000-0000-0000-0000-000000000001")]
    public async Task InactiveManagementRequiresAdministrator(string suffix)
    {
        var response = await _client.GetAsync(Route + suffix + "?includeInactive=true");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AdministratorCanCreateUpdateDeactivateAndListInactive()
    {
        using var create = AdminRequest(HttpMethod.Post, Route, new { name = " Plumbing ", description = "Pipes" });
        var created = await _client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var category = (await created.Content.ReadFromJsonAsync<ServiceCategoryResponse>())!;
        Assert.Equal("Plumbing", category.Name);

        using var update = AdminRequest(HttpMethod.Put, $"{Route}/{category.CategoryId}", new { name = "Plumbing Repairs" });
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(update)).StatusCode);

        using var deactivate = AdminRequest(HttpMethod.Patch, $"{Route}/{category.CategoryId}/status", new { isActive = false });
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(deactivate)).StatusCode);

        Assert.Empty((await _client.GetFromJsonAsync<List<ServiceCategoryResponse>>(Route))!);
        using var listInactive = AdminRequest(HttpMethod.Get, Route + "?includeInactive=true", null);
        var all = await (await _client.SendAsync(listInactive)).Content.ReadFromJsonAsync<List<ServiceCategoryResponse>>();
        var only = Assert.Single(all!);
        Assert.Equal("Plumbing Repairs", only.Name);
        Assert.False(only.IsActive);
    }

    private static HttpRequestMessage AdminRequest(HttpMethod method, string url, object? body)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add(TestAdminAuthHandler.Header, "admin");
        return request;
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
        Assert.Equal(new[] { "AdminSession", "AdminSessionRefreshToken", "ArrivalReport", "AuditLog", "Booking", "BookingCancellationCase", "BookingMessage", "BookingStatusHistory", "CommissionAllocation", "CommissionRateVersion", "CompletionReview", "DeliveryAssignment", "DeliveryConfirmation", "DeliveryItem", "DeliveryStatusHistory", "DisasterInformation", "DisasterPreparednessGuidance", "Donation", "DonationItem", "DonationStatusHistory", "EmailOtpChallenge", "EmergencyContact", "EvacuationGuidance", "GuestAccount", "GuestLocation", "GuestRequestUsage", "GuestSession", "InventoryAllocation", "InventoryItem", "InventoryReceipt", "InventoryTransaction", "InventoryTransfer", "Job", "JobFinancialAmount", "JobIssue", "JobPayment", "JobRating", "JobRatingModeration", "JobResolution", "JobStatusHistory", "MobileRefreshToken", "MobileSession", "NearFixComplaint", "NearFixComplaintHistory", "Notification", "PasswordRecoveryChallenge", "PasswordResetToken", "PickupCredential", "Provider", "ProviderCategory", "ProviderIdentityCase", "ProviderInactivityReminder", "ProviderReactivationRequest", "ProviderReminderAttempt", "ProviderSchedule", "ProviderServiceRegistration", "Quotation", "QuotationItem", "RegistrationOtpChallenge", "ReliefDelivery", "ReliefHub", "ReliefRequest", "ReliefRequestItem", "ReliefRequestStatusHistory", "RequestScreeningFlag", "RequestScreeningResult", "RequestScreeningReview", "Role", "RoleApplication", "ServiceCatalogEntry", "ServiceCategory", "ServiceLabourChargeVersion", "Shelter", "SosAlertRecipient", "SosRequest", "SosRequestHistory", "StartWorkRequest", "StartWorkRequestHistory", "TransportSetting", "User", "UserCredential", "UserExternalLogin", "UserProfile", "UserRole", "VolunteerPresence" },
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
        Assert.Equal(8, designProviders!.GetCheckConstraints().Count());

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
        // The snapshot is current; check the frozen Common Backend delta separately
        // so this historical contract remains valid after later feature migrations.
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!;
        var snapshotModel = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot.Model);
        GuestPendingSchemaAssertions.AssertSnapshotMatches(db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshotModel.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
        var assembly = db.GetService<IMigrationsAssembly>();
        var securedOtpMigration = assembly.CreateMigration(assembly.Migrations["20261126163906_SecureEmailOtpChallenges"],
            db.Database.ProviderName!);
        var securedOtpModel = db.GetService<IModelRuntimeInitializer>().Initialize(securedOtpMigration.TargetModel);
        var commonBackend = assembly.CreateMigration(assembly.Migrations["20261127233441_AddCommonBackendWithSecurity"],
            db.Database.ProviderName!);
        var commonModel = db.GetService<IModelRuntimeInitializer>().Initialize(commonBackend.TargetModel);
        var changes = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            securedOtpModel.GetRelationalModel(), commonModel.GetRelationalModel());
        Assert.Equal(new[] { "audit_logs", "notifications", "role_applications" },
            changes.OfType<CreateTableOperation>().Select(table => table.Name).OrderBy(name => name).ToArray());
        Assert.Equal(new[] { "ix_audit_logs_actor_history", "ix_audit_logs_entity_history",
                "ix_audit_logs_history", "ix_audit_logs_module_history", "ix_notifications_user_history", "ix_notifications_user_unread_history",
                "ix_role_applications_reviewed_by", "ix_role_applications_role_id", "ix_role_applications_status_history",
                "ix_role_applications_user_history", "ux_role_applications_pending" },
            changes.OfType<CreateIndexOperation>().Select(index => index.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(14, changes.Count); // Three tables and eleven indexes; public already exists.
        Assert.Equal(new[] { "AdminSession", "AdminSessionRefreshToken", "ArrivalReport", "AuditLog", "Booking", "BookingCancellationCase", "BookingMessage", "BookingStatusHistory", "CommissionAllocation", "CommissionRateVersion", "CompletionReview", "DeliveryAssignment", "DeliveryConfirmation", "DeliveryItem", "DeliveryStatusHistory", "DisasterInformation", "DisasterPreparednessGuidance", "Donation", "DonationItem", "DonationStatusHistory", "EmailOtpChallenge", "EmergencyContact", "EvacuationGuidance", "GuestAccount", "GuestLocation", "GuestRequestUsage", "GuestSession", "InventoryAllocation", "InventoryItem", "InventoryReceipt", "InventoryTransaction", "InventoryTransfer", "Job", "JobFinancialAmount", "JobIssue", "JobPayment", "JobRating", "JobRatingModeration", "JobResolution", "JobStatusHistory", "MobileRefreshToken", "MobileSession", "NearFixComplaint", "NearFixComplaintHistory", "Notification", "PasswordRecoveryChallenge", "PasswordResetToken", "PickupCredential", "Provider", "ProviderCategory", "ProviderIdentityCase", "ProviderInactivityReminder", "ProviderReactivationRequest", "ProviderReminderAttempt", "ProviderSchedule", "ProviderServiceRegistration", "Quotation", "QuotationItem", "RegistrationOtpChallenge", "ReliefDelivery", "ReliefHub", "ReliefRequest", "ReliefRequestItem", "ReliefRequestStatusHistory", "RequestScreeningFlag", "RequestScreeningResult", "RequestScreeningReview", "Role", "RoleApplication", "ServiceCatalogEntry", "ServiceCategory", "ServiceLabourChargeVersion", "Shelter", "SosAlertRecipient", "SosRequest", "SosRequestHistory", "StartWorkRequest", "StartWorkRequestHistory", "TransportSetting", "User", "UserCredential", "UserExternalLogin", "UserProfile", "UserRole", "VolunteerPresence" },
            snapshotModel.GetEntityTypes().Select(entity => entity.Name.Split('.').Last()).OrderBy(name => name));
        Assert.Equal(new[] { migration, providerMigration, "20261126091113_AddAuthenticationBaseline",
                "20261126093325_AddUserRolesRoleIdIndex", "20261126095357_AddEmailOtpChallenges", "20261126163906_SecureEmailOtpChallenges",
                "20261127233441_AddCommonBackendWithSecurity", "20261128155037_AddNearFixProviderServices",
                "20261128175124_AddNearFixProviderServiceCoverage", "20261128190230_AddNearFixProviderAvailability", "20261128200713_AddNearFixBookings", "20261129231339_AddNearFixJobs", "20261130032354_IntegrateNearFixJobs", "20261130044431_CompleteNearFixJobs", "20261130065054_ResolveNearFixDisputes", "20261130110303_AddNearFixPayments", "20261130115329_EnableNearFixPaymentRetries", "20261130122300_AddNearFixRatings", "20261130122424_AddNearFixRatingParticipantKeys", "20261130125321_AddNearFixComplaints", "20261130175147_AddNearFixServiceLabourPricing", "20261201000100_EnforceMaximumTwoAdminAccounts", "20261201113724_AddPersistedAdminSessions", "20261201114749_AddAdminRefreshRotation", "20261201213143_AddRegistrationVerification","20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications", "20261202163506_RescueLinkDisasterRelief", "20261202164325_AddGuestAndProviderIdentityPersistence", "20261203212203_AddRescueLinkSos", "20261203213132_AddSosCommunicationStatus", "20261203214332_AddSosAuditEntityTypes", "20261203223830_AddNearFixProviderSchedule", "20261204024312_AddNearFixQuotations",                 "20261205093329_AddRescueLinkDonationLogisticsAndScreening", "20261205134358_AddAdminUsernameSupport",
                "20261207201921_AddGuestAgreement", "20261208121649_Task24_GuestReliefOwnership",
                "20261209060454_AddPickupCredentials", "20261210055231_AddVolunteerTasks", "20261210081536_AddIdentityFacePhoto", "20261210094158_AddUserExternalLogins", "20261210142614_NearFixBookingTimersAndCancellationRequests" },
            db.Database.GetMigrations());
        var otpSecuritySql = Assert.IsType<SqlOperation>(Assert.Single(securedOtpMigration.UpOperations)).Sql;
        Assert.Contains("REVOKE ALL PRIVILEGES ON TABLE public.email_otp_challenges FROM PUBLIC", otpSecuritySql);
        Assert.Contains("ALTER TABLE public.email_otp_challenges ENABLE ROW LEVEL SECURITY", otpSecuritySql);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.email_otp_challenges TO postgres", otpSecuritySql);
        // Retain the authentication assertions against the complete model, since those
        // tables must no longer appear among pending create operations.
        var allOperations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null,
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        var tables = allOperations.OfType<CreateTableOperation>().ToDictionary(table => table.Name);
        Assert.Equal(new[] { "DeliveryAssignments", "DeliveryConfirmations", "DeliveryItems", "DeliveryStatusHistory", "Disasters", "DonationItems", "DonationStatusHistory", "Donations", "EvacuationGuidance", "InventoryAllocations", "InventoryItems", "InventoryReceipts", "InventoryTransactions", "InventoryTransfers", "PickupCredentials", "PreparednessGuidance", "ReliefDeliveries", "ReliefHubs", "ReliefRequestItems", "ReliefRequestStatusHistory", "ReliefRequests", "RequestScreeningFlags", "RequestScreeningResults", "RequestScreeningReviews", "Shelters", "VolunteerPresence", "admin_session_refresh_tokens", "admin_sessions", "arrival_reports", "audit_logs", "booking_cancellation_requests", "booking_messages", "booking_status_history", "bookings", "commission_allocations", "commission_rate_versions", "complaint_history", "complaints", "completion_reviews", "email_otp_challenges", "emergency_contacts", "guest_accounts", "guest_locations", "guest_request_usage", "guest_sessions", "job_financial_amounts", "job_issues", "job_payments", "job_rating_moderation", "job_ratings", "job_resolutions", "job_status_history", "jobs", "mobile_refresh_tokens", "mobile_sessions", "notifications", "password_recovery_challenges", "password_reset_tokens", "provider_categories", "provider_identity_cases", "provider_inactivity_reminders", "provider_reactivation_requests", "provider_reminder_attempts", "provider_schedules", "provider_services", "providers", "quotation_items", "quotations", "registration_otp_challenges", "role_applications", "roles", "service_categories", "service_labour_charge_versions", "services", "sos_alert_recipients", "sos_request_history", "sos_requests", "start_work_request_history", "start_work_requests", "transport_settings", "user_credentials", "user_external_logins", "user_profiles", "user_roles", "users" },
            tables.Keys.OrderBy(name => name, StringComparer.Ordinal));
        var authenticationColumns = new Dictionary<string, string[]>
        {
            ["users"] = ["user_id", "login_identifier", "normalized_login_identifier", "account_status", "created_at", "updated_at", "last_login_at", "username", "normalized_username"],
            ["roles"] = ["role_id", "role_code", "scope", "description"],
            ["user_credentials"] = ["user_id", "password_hash", "password_changed_at", "created_at"],
            ["user_profiles"] = ["user_id", "display_name", "profile_image_url", "mobile_number", "terms_accepted_at_utc", "privacy_accepted_at_utc", "created_at", "updated_at"],
            ["user_roles"] = ["user_id", "role_id", "assigned_at"]
        };
        foreach (var (tableName, columns) in authenticationColumns)
        {
            var table = tables[tableName];
            Assert.Equal(columns.OrderBy(name => name), table.Columns.Select(column => column.Name).OrderBy(name => name));
            Assert.Equal(tableName == "roles" ? new[] { "role_id" }
                : tableName == "user_roles" ? new[] { "user_id", "role_id" } : new[] { "user_id" }, table.PrimaryKey!.Columns);
        }
        Assert.Equal(new[] { "credentials_password_hash_not_empty", "roles_valid_role_scope", "user_profiles_name_length",
                "user_profiles_name_not_empty", "users_login_not_empty", "users_normalized_login_not_empty", "users_valid_account_status", "users_valid_username" },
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

        var otp = tables["email_otp_challenges"];
        Assert.Equal("public", otp.Schema);
        Assert.Equal(new[] { "user_id" }, otp.PrimaryKey!.Columns);
        Assert.Equal(new (string Name, string? Type, bool Nullable)[]
        {
            ("consumed_at", "timestamp with time zone", true), ("created_at", "timestamp with time zone", false),
            ("expires_at", "timestamp with time zone", false), ("failed_attempts", "integer", false),
            ("otp_hash", "bytea", false), ("sent_at", "timestamp with time zone", true), ("user_id", "uuid", false)
        }, otp.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
            .Select(column => (column.Name, column.ColumnType, column.IsNullable)));
        Assert.Equal("now()", otp.Columns.Single(column => column.Name == "created_at").DefaultValueSql);
        Assert.Equal(0, otp.Columns.Single(column => column.Name == "failed_attempts").DefaultValue);
        Assert.Equal(new[]
        {
            ("ck_email_otp_challenges_consumed_at_after_creation", "consumed_at IS NULL OR consumed_at >= created_at"),
            ("ck_email_otp_challenges_expiry_after_creation", "expires_at > created_at"),
            ("ck_email_otp_challenges_failed_attempts_range", "failed_attempts BETWEEN 0 AND 5"),
            ("ck_email_otp_challenges_otp_hash_length", "octet_length(otp_hash) = 32"),
            ("ck_email_otp_challenges_sent_at_after_creation", "sent_at IS NULL OR sent_at >= created_at")
        }, otp.CheckConstraints.OrderBy(check => check.Name, StringComparer.Ordinal).Select(check => (check.Name, check.Sql)));
        var otpForeignKey = Assert.Single(otp.ForeignKeys);
        Assert.Equal("public", otpForeignKey.PrincipalSchema);
        Assert.Equal("users", otpForeignKey.PrincipalTable);
        Assert.Equal(new[] { "user_id" }, otpForeignKey.Columns);
        Assert.Equal(new[] { "user_id" }, otpForeignKey.PrincipalColumns);
        Assert.Equal(ReferentialAction.Cascade, otpForeignKey.OnDelete);
        Assert.DoesNotContain(allOperations.OfType<CreateIndexOperation>(), index => index.Table == "email_otp_challenges");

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
            ("created_at", "timestamp with time zone", false), ("event_id", "uuid", true),
            ("is_read", "boolean", false),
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
            ["ix_admin_session_refresh_tokens_session_consumed"] = ("admin_session_refresh_tokens", ["session_id", "consumed_at_utc"], false),
            ["ix_admin_sessions_absolute_expires_at_utc"] = ("admin_sessions", ["absolute_expires_at_utc"], false),
            ["ix_admin_sessions_user_expiry_revocation"] = ("admin_sessions", ["user_id", "absolute_expires_at_utc", "revoked_at_utc"], false),
            ["ux_admin_session_refresh_tokens_token_hash"] = ("admin_session_refresh_tokens", ["token_hash"], true),
            ["IX_user_roles_role_id"] = ("user_roles", ["role_id"], false),
            ["IX_user_external_logins_provider_provider_user_id"] = ("user_external_logins", ["provider", "provider_user_id"], true),
            ["IX_user_external_logins_user_id_provider"] = ("user_external_logins", ["user_id", "provider"], true),
            ["roles_role_code_key"] = ("roles", ["role_code"], true),
            ["users_normalized_login_identifier_key"] = ("users", ["normalized_login_identifier"], true),
            ["users_normalized_username_key"] = ("users", ["normalized_username"], true),
            ["ix_audit_logs_history"] = ("audit_logs", ["created_at", "audit_id"], false),
            ["ix_audit_logs_actor_history"] = ("audit_logs", ["actor_user_id", "created_at", "audit_id"], false),
            ["ix_audit_logs_module_history"] = ("audit_logs", ["module", "created_at", "audit_id"], false),
            ["ix_audit_logs_entity_history"] = ("audit_logs", ["entity_type", "entity_id", "created_at", "audit_id"], false),
            ["ix_notifications_user_history"] = ("notifications", ["user_id", "created_at", "notification_id"], false),
            ["ix_notifications_user_unread_history"] = ("notifications", ["user_id", "is_read", "created_at", "notification_id"], false),
            ["ux_notifications_nearfix_event"] = ("notifications", ["user_id", "notification_type", "reference_id"], true),
            ["ux_notifications_nearfix_attempt"] = ("notifications", ["user_id", "notification_type", "event_id"], true),
            ["ux_role_applications_pending"] = ("role_applications", ["user_id", "role_id"], true),
            ["ix_role_applications_user_history"] = ("role_applications", ["user_id", "created_at", "application_id"], false),
            ["ix_role_applications_status_history"] = ("role_applications", ["status", "created_at", "application_id"], false),
            ["ix_role_applications_role_id"] = ("role_applications", ["role_id"], false),
            ["ix_role_applications_reviewed_by"] = ("role_applications", ["reviewed_by"], false),
            ["IX_mobile_refresh_tokens_session_id"] = ("mobile_refresh_tokens", ["session_id"], false),
            ["IX_mobile_refresh_tokens_token_hash"] = ("mobile_refresh_tokens", ["token_hash"], true),
            ["IX_mobile_sessions_user_id_revoked_at_utc"] = ("mobile_sessions", ["user_id", "revoked_at_utc"], false),
            ["IX_password_reset_tokens_token_hash"] = ("password_reset_tokens", ["token_hash"], true),
            ["IX_password_reset_tokens_user_id"] = ("password_reset_tokens", ["user_id"], false),
            ["ix_guest_accounts_converted_user"] = ("guest_accounts", ["converted_user_id"], false),
            ["ix_guest_sessions_expiry"] = ("guest_sessions", ["expires_at_utc"], false),
            ["ix_guest_sessions_guest"] = ("guest_sessions", ["guest_id"], false),
            ["ux_guest_sessions_token_hash"] = ("guest_sessions", ["token_hash"], true),
            ["ux_guest_usage_idempotency"] = ("guest_request_usage", ["guest_id", "idempotency_key"], true),
            ["ux_guest_locations_request"] = ("guest_locations", ["guest_id", "request_reference"], true),
            ["ix_provider_identity_owner"] = ("provider_identity_cases", ["user_id"], false),
            ["ix_provider_identity_status"] = ("provider_identity_cases", ["status"], false),
            ["ix_provider_identity_reviewer"] = ("provider_identity_cases", ["reviewed_by"], false),
            ["IX_emergency_contacts_user_id"] = ("emergency_contacts", ["user_id"], false),
            ["IX_emergency_contacts_user_id_normalized_phone_number"] = ("emergency_contacts", ["user_id", "normalized_phone_number"], true),
            ["IX_sos_alert_recipients_emergency_contact_id"] = ("sos_alert_recipients", ["emergency_contact_id"], false),
            ["IX_sos_alert_recipients_sos_request_id"] = ("sos_alert_recipients", ["sos_request_id"], false),
            ["IX_sos_request_history_sos_request_id_changed_at_utc"] = ("sos_request_history", ["sos_request_id", "changed_at_utc"], false),
            ["IX_sos_requests_owner_guest_id_client_request_id"] = ("sos_requests", ["owner_guest_id", "client_request_id"], true),
            ["IX_sos_requests_owner_user_id_client_request_id"] = ("sos_requests", ["owner_user_id", "client_request_id"], true),
            ["IX_sos_requests_review_status_server_received_at_utc"] = ("sos_requests", ["review_status", "server_received_at_utc"], false)
        };
        var publicIndexes = allOperations.OfType<CreateIndexOperation>().Where(index => index.Schema == "public").ToArray();
        Assert.Equal(expectedIndexes.Keys.OrderBy(name => name, StringComparer.Ordinal),
            publicIndexes.Select(index => index.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.All(publicIndexes, index =>
        {
            var expected = expectedIndexes[index.Name];
            Assert.Equal(expected.Table, index.Table);
            Assert.Equal(expected.Columns, index.Columns);
            Assert.Equal(expected.Unique, index.IsUnique);
        });
        Assert.Equal("normalized_username IS NOT NULL",
            publicIndexes.Single(index => index.Name == "users_normalized_username_key").Filter);
        Assert.Equal("owner_guest_id IS NOT NULL",
            publicIndexes.Single(index => index.Name == "IX_sos_requests_owner_guest_id_client_request_id").Filter);
        Assert.Equal("owner_user_id IS NOT NULL",
            publicIndexes.Single(index => index.Name == "IX_sos_requests_owner_user_id_client_request_id").Filter);
        Assert.Equal(new[] { false, true, true }, changes.OfType<CreateIndexOperation>()
            .Single(index => index.Name == "ix_notifications_user_history").IsDescending);
        Assert.Equal(new[] { false, false, true, true }, changes.OfType<CreateIndexOperation>()
            .Single(index => index.Name == "ix_notifications_user_unread_history").IsDescending);
        Assert.Empty(changes.OfType<EnsureSchemaOperation>());
        Assert.All(changes, change =>
        {
            Assert.True(change is CreateTableOperation or CreateIndexOperation);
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

// Test-only scheme: authenticates an admin principal only when the test marker header is present.
internal sealed class TestAdminAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestAdmin";
    public const string Header = "X-Test-Admin";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var value) || value != "admin")
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
