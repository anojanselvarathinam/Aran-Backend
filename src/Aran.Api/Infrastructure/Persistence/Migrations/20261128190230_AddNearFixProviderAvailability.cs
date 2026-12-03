using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixProviderAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $preflight$
                BEGIN
                    IF current_user <> 'postgres' OR NOT EXISTS
                        (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
                        RAISE EXCEPTION 'Provider Availability requires the existing postgres backend owner with BYPASSRLS.';
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
                        WHERE "MigrationId" = '20261128175124_AddNearFixProviderServiceCoverage') THEN
                        RAISE EXCEPTION 'Deploy prerequisite NearFix migrations before Provider Availability.';
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                        WHERE n.nspname='nearfix' AND c.relname='providers' AND c.relkind='r') THEN
                        RAISE EXCEPTION 'Existing nearfix.providers table is required.';
                    END IF;
                END $preflight$;
                """);
            migrationBuilder.AddColumn<string>(
                name: "deactivation_reason",
                schema: "nearfix",
                table: "providers",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "inactivity_cycle_id",
                schema: "nearfix",
                table: "providers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "offline_since_utc",
                schema: "nearfix",
                table: "providers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "provider_inactivity_reminders",
                schema: "nearfix",
                columns: table => new
                {
                    reminder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cycle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offline_since_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    confirmed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_inactivity_reminders", x => x.reminder_id);
                    table.CheckConstraint("ck_provider_reminder_attempts", "attempt_count BETWEEN 0 AND 3");
                    table.CheckConstraint("ck_provider_reminder_confirmation", "confirmed_at_utc IS NULL OR (submitted_at_utc IS NOT NULL AND confirmed_at_utc >= submitted_at_utc)");
                    table.CheckConstraint("ck_provider_reminder_status", "status IN ('Pending','Sending','Submitted','Failed','Uncertain')");
                    table.CheckConstraint("ck_provider_reminder_submission", "(status = 'Submitted') = (submitted_at_utc IS NOT NULL) AND (submitted_at_utc IS NULL OR submitted_at_utc >= created_at_utc)");
                    table.ForeignKey(
                        name: "FK_provider_inactivity_reminders_providers_provider_id",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "provider_reactivation_requests",
                schema: "nearfix",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cycle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    review_notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_reactivation_requests", x => x.request_id);
                    table.CheckConstraint("ck_provider_reactivation_review", "(status = 'Pending' AND reviewed_at_utc IS NULL AND reviewed_by IS NULL) OR (status <> 'Pending' AND reviewed_at_utc IS NOT NULL AND reviewed_by IS NOT NULL AND reviewed_at_utc >= requested_at_utc)");
                    table.CheckConstraint("ck_provider_reactivation_status", "status IN ('Pending','Approved','Rejected')");
                    table.ForeignKey(
                        name: "FK_provider_reactivation_requests_providers_provider_id",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "provider_reminder_attempts",
                schema: "nearfix",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reminder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_reminder_attempts", x => x.attempt_id);
                    table.CheckConstraint("ck_provider_attempt_completion", "(status = 'Started') = (completed_at_utc IS NULL) AND (completed_at_utc IS NULL OR completed_at_utc >= started_at_utc)");
                    table.CheckConstraint("ck_provider_attempt_number", "number BETWEEN 1 AND 3");
                    table.CheckConstraint("ck_provider_attempt_status", "status IN ('Started','Submitted','Failed','Uncertain')");
                    table.ForeignKey(
                        name: "FK_provider_reminder_attempts_provider_inactivity_reminders_re~",
                        column: x => x.reminder_id,
                        principalSchema: "nearfix",
                        principalTable: "provider_inactivity_reminders",
                        principalColumn: "reminder_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_providers_deactivation_reason",
                schema: "nearfix",
                table: "providers",
                sql: "deactivation_reason IS NULL OR (NOT is_active AND deactivation_reason IN ('Inactivity', 'Administrative'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_providers_offline_cycle",
                schema: "nearfix",
                table: "providers",
                sql: "(offline_since_utc IS NULL) = (inactivity_cycle_id IS NULL) AND (NOT is_available OR offline_since_utc IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_provider_inactivity_reminders_provider_id_cycle_id",
                schema: "nearfix",
                table: "provider_inactivity_reminders",
                columns: new[] { "provider_id", "cycle_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_provider_reactivation_requests_provider_id",
                schema: "nearfix",
                table: "provider_reactivation_requests",
                column: "provider_id",
                unique: true,
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_provider_reminder_attempts_reminder_id_number",
                schema: "nearfix",
                table: "provider_reminder_attempts",
                columns: new[] { "reminder_id", "number" },
                unique: true);

            // Existing provider ACL/RLS state is untouched; new lifecycle tables deny
            // direct Supabase clients and are accessed only through the trusted backend.
            migrationBuilder.Sql("""
                DO $access$
                DECLARE target text; object_id oid; grantee_name text;
                    client_name text; reachable record; privilege_name text;
                BEGIN
                    FOREACH target IN ARRAY ARRAY['provider_inactivity_reminders',
                        'provider_reminder_attempts', 'provider_reactivation_requests'] LOOP
                        object_id := to_regclass(format('nearfix.%I', target));
                        EXECUTE format('ALTER TABLE nearfix.%I ENABLE ROW LEVEL SECURITY', target);
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM PUBLIC', target);
                        FOR grantee_name IN SELECT DISTINCT r.rolname FROM pg_class c
                            CROSS JOIN LATERAL aclexplode(c.relacl) a
                            JOIN pg_roles r ON r.oid=a.grantee
                            WHERE c.oid=object_id AND r.rolname <> 'postgres' LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM %I', target, grantee_name);
                        END LOOP;
                        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
                            WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
                            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
                            RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.%', target;
                        END IF;
                        FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                                FOR reachable IN SELECT oid FROM pg_roles WHERE rolname=client_name
                                    OR pg_has_role(client_name, oid, 'USAGE') OR pg_has_role(client_name, oid, 'SET') LOOP
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE',
                                        'TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
                                        IF has_table_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client table access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','REFERENCES'] LOOP
                                        IF has_any_column_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client column access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                END LOOP;
                            END IF;
                        END LOOP;
                    END LOOP;
                END $access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provider_reactivation_requests",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "provider_reminder_attempts",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "provider_inactivity_reminders",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_providers_deactivation_reason",
                schema: "nearfix",
                table: "providers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_providers_offline_cycle",
                schema: "nearfix",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "deactivation_reason",
                schema: "nearfix",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "inactivity_cycle_id",
                schema: "nearfix",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "offline_since_utc",
                schema: "nearfix",
                table: "providers");
        }
    }
}
