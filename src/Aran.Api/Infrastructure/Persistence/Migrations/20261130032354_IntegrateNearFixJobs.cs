using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IntegrateNearFixJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.AddColumn<DateTime>(
                name: "cancelled_at_utc",
                schema: "nearfix",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "agreed_distance_km",
                schema: "nearfix",
                table: "bookings",
                type: "numeric(12,3)",
                precision: 12,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "agreed_transport_charge_lkr",
                schema: "nearfix",
                table: "bookings",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "agreed_transport_rate_lkr_per_km",
                schema: "nearfix",
                table: "bookings",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "arrival_verified",
                schema: "nearfix",
                table: "bookings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "booking_type",
                schema: "nearfix",
                table: "bookings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Legacy");

            migrationBuilder.AddColumn<DateTime>(
                name: "cancellation_deadline_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "cancellation_reminder_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "cancellation_reminder_sent_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cancelled_by_user_id",
                schema: "nearfix",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "transport_charge_eligible",
                schema: "nearfix",
                table: "bookings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "transport_rate_consent_version",
                schema: "nearfix",
                table: "bookings",
                type: "uuid",
                nullable: true);

            // Historical requests cannot be reliably classified as Instant or SameDay.
            // They require an explicit customer edit before a pending request is accepted.
            migrationBuilder.Sql("ALTER TABLE nearfix.bookings ALTER COLUMN booking_type DROP DEFAULT;");

            migrationBuilder.CreateTable(
                name: "start_work_requests",
                schema: "nearfix",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reminder_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reminder_sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_start_work_requests", x => x.request_id);
                    table.CheckConstraint("ck_start_work_request_status", "status IN ('Pending','Approved','Rejected','Expired','Cancelled')");
                    table.ForeignKey(
                        name: "FK_start_work_requests_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "transport_settings",
                schema: "nearfix",
                columns: table => new
                {
                    setting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_lkr_per_km = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    version = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transport_settings", x => x.setting_id);
                    table.CheckConstraint("ck_transport_settings_rate", "rate_lkr_per_km >= 0");
                });

            migrationBuilder.CreateTable(
                name: "start_work_request_history",
                schema: "nearfix",
                columns: table => new
                {
                    history_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    new_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_start_work_request_history", x => x.history_id);
                    table.CheckConstraint("ck_start_work_history_status", "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status = 'Pending' AND new_status IN ('Approved','Rejected','Expired','Cancelled'))");
                    table.ForeignKey(
                        name: "FK_start_work_request_history_start_work_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "nearfix",
                        principalTable: "start_work_requests",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_notifications_nearfix_event",
                schema: "public",
                table: "notifications",
                columns: new[] { "user_id", "notification_type", "reference_id" },
                unique: true,
                filter: "reference_id IS NOT NULL AND notification_type LIKE 'NearFix%'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs",
                sql: "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL AND cancelled_at_utc IS NULL) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs",
                sql: "status IN ('Pending','InProgress','AwaitingConfirmation','Completed','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                sql: "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status = 'Completed')))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_transport",
                schema: "nearfix",
                table: "bookings",
                sql: "(agreed_transport_rate_lkr_per_km IS NULL OR agreed_transport_rate_lkr_per_km >= 0) AND (agreed_distance_km IS NULL OR agreed_distance_km >= 0) AND (agreed_transport_charge_lkr IS NULL OR agreed_transport_charge_lkr >= 0) AND (NOT transport_charge_eligible OR arrival_verified)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_type",
                schema: "nearfix",
                table: "bookings",
                sql: "booking_type IN ('Legacy','Advance','SameDay','Instant')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting')");

            migrationBuilder.CreateIndex(
                name: "ix_start_work_request_history_request",
                schema: "nearfix",
                table: "start_work_request_history",
                columns: new[] { "request_id", "created_at_utc" });

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION nearfix.guard_job_lifecycle() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP IN ('DELETE','TRUNCATE') THEN
                        RAISE EXCEPTION 'Jobs cannot be deleted or truncated.' USING ERRCODE = '42501';
                    END IF;
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.status <> 'Pending' OR NOT EXISTS
                            (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id
                                AND b.provider_id = NEW.provider_id AND b.status = 'Accepted') THEN
                            RAISE EXCEPTION 'A new job must reserve an accepted booking.' USING ERRCODE = '23514';
                        END IF;
                    ELSE
                        IF (NEW.job_id, NEW.booking_id, NEW.provider_id, NEW.created_at_utc)
                            IS DISTINCT FROM (OLD.job_id, OLD.booking_id, OLD.provider_id, OLD.created_at_utc)
                            OR NEW.updated_at_utc < OLD.updated_at_utc
                            OR (OLD.started_at_utc IS NOT NULL AND NEW.started_at_utc IS DISTINCT FROM OLD.started_at_utc)
                            OR (OLD.work_completed_at_utc IS NOT NULL AND NEW.work_completed_at_utc IS DISTINCT FROM OLD.work_completed_at_utc)
                            OR (OLD.confirmed_at_utc IS NOT NULL AND NEW.confirmed_at_utc IS DISTINCT FROM OLD.confirmed_at_utc)
                            OR (OLD.cancelled_at_utc IS NOT NULL AND NEW.cancelled_at_utc IS DISTINCT FROM OLD.cancelled_at_utc)
                            OR NOT ((OLD.status = 'Pending' AND NEW.status IN ('InProgress','Cancelled'))
                                OR (OLD.status = 'InProgress' AND NEW.status = 'AwaitingConfirmation')
                                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status = 'Completed')) THEN
                            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END $body$;

                CREATE FUNCTION nearfix.require_integrated_job_state() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id
                            AND b.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Cancelled job requires cancelled booking.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW.status = 'InProgress' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.start_work_requests r WHERE r.job_id = NEW.job_id
                            AND r.status = 'Approved') THEN
                        RAISE EXCEPTION 'Job start requires customer-approved request.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_integrated_job_state() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER trg_integrated_job_state AFTER UPDATE ON nearfix.jobs
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    EXECUTE FUNCTION nearfix.require_integrated_job_state();

                CREATE FUNCTION nearfix.require_cancelled_booking_job() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF OLD.status = 'Accepted' AND NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id
                            AND j.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Accepted booking cancellation requires cancelled job.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_cancelled_booking_job() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER trg_cancelled_booking_job AFTER UPDATE ON nearfix.bookings
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    EXECUTE FUNCTION nearfix.require_cancelled_booking_job();

                CREATE FUNCTION nearfix.guard_start_work_request() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Start Work requests cannot be deleted.' USING ERRCODE = '42501';
                    END IF;
                    IF TG_OP = 'INSERT' AND (NEW.status <> 'Pending' OR NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j JOIN nearfix.bookings b
                            ON b.booking_id = j.booking_id WHERE j.job_id = NEW.job_id
                            AND j.status = 'Pending' AND b.status = 'Accepted')) THEN
                        RAISE EXCEPTION 'Start Work request requires a pending accepted job.' USING ERRCODE = '23514';
                    END IF;
                    IF TG_OP = 'UPDATE' AND
                        ((NEW.request_id, NEW.job_id, NEW.created_at_utc) IS DISTINCT FROM
                            (OLD.request_id, OLD.job_id, OLD.created_at_utc)
                        OR (NEW.reminder_at_utc, NEW.expires_at_utc) IS DISTINCT FROM
                            (OLD.reminder_at_utc, OLD.expires_at_utc)
                        OR NOT ((OLD.status = 'Pending' AND NEW.status IN
                            ('Approved','Rejected','Expired','Cancelled'))
                            OR (OLD.status = 'Pending' AND NEW.status = 'Pending'
                                AND OLD.reminder_sent_at_utc IS NULL
                                AND NEW.reminder_sent_at_utc IS NOT NULL
                                AND NEW.updated_at_utc = OLD.updated_at_utc))
                        OR NEW.updated_at_utc < OLD.updated_at_utc) THEN
                        RAISE EXCEPTION 'Invalid Start Work request transition.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.guard_start_work_request() FROM PUBLIC;
                CREATE TRIGGER trg_start_work_request_guard BEFORE INSERT OR UPDATE OR DELETE
                    ON nearfix.start_work_requests FOR EACH ROW
                    EXECUTE FUNCTION nearfix.guard_start_work_request();

                CREATE FUNCTION nearfix.require_start_work_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF NEW.status = 'Approved' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j JOIN nearfix.bookings b
                            ON b.booking_id = j.booking_id WHERE j.job_id = NEW.job_id
                            AND j.status = 'InProgress' AND b.status = 'Accepted') THEN
                        RAISE EXCEPTION 'Approval requires an officially started accepted job.' USING ERRCODE = '23514';
                    END IF;
                    IF TG_OP = 'INSERT' OR NEW.status IS DISTINCT FROM OLD.status THEN
                        IF NOT EXISTS (SELECT 1 FROM nearfix.start_work_request_history h
                            WHERE h.request_id = NEW.request_id AND h.new_status = NEW.status
                                AND h.created_at_utc = NEW.updated_at_utc
                                AND h.previous_status IS NOT DISTINCT FROM
                                    CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD.status END) THEN
                            RAISE EXCEPTION 'Start Work transition requires durable history.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_start_work_history() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER trg_start_work_requires_history
                    AFTER INSERT OR UPDATE ON nearfix.start_work_requests
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    EXECUTE FUNCTION nearfix.require_start_work_history();

                CREATE FUNCTION nearfix.reject_start_work_history_mutation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    RAISE EXCEPTION 'Start Work history is append-only.' USING ERRCODE = '42501';
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_start_work_history_mutation() FROM PUBLIC;
                CREATE TRIGGER trg_start_work_history_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.start_work_request_history
                    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_start_work_history_mutation();

                ALTER TABLE nearfix.start_work_requests ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.start_work_request_history ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.transport_settings ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON TABLE nearfix.start_work_requests, nearfix.start_work_request_history,
                    nearfix.transport_settings FROM PUBLIC;
                DO $access$ DECLARE role_name text; BEGIN
                    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
                            EXECUTE format('REVOKE ALL ON TABLE nearfix.start_work_requests, nearfix.start_work_request_history, nearfix.transport_settings FROM %I', role_name);
                        END IF;
                    END LOOP;
                END $access$;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_start_work_requests_history",
                schema: "nearfix",
                table: "start_work_requests",
                columns: new[] { "job_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_start_work_requests_active_job",
                schema: "nearfix",
                table: "start_work_requests",
                column: "job_id",
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $guard$ BEGIN RAISE EXCEPTION 'NearFix lifecycle integration contains durable approval and audit data; destructive rollback is disabled.'; END $guard$;");
            migrationBuilder.DropTable(
                name: "start_work_request_history",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "transport_settings",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "start_work_requests",
                schema: "nearfix");

            migrationBuilder.DropIndex(
                name: "ux_notifications_nearfix_event",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_transport",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_type",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "cancelled_at_utc",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "agreed_distance_km",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "agreed_transport_charge_lkr",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "agreed_transport_rate_lkr_per_km",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "arrival_verified",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "booking_type",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancellation_deadline_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancellation_reminder_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancellation_reminder_sent_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancelled_by_user_id",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "transport_charge_eligible",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "transport_rate_consent_version",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs",
                sql: "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs",
                sql: "status IN ('Pending','InProgress','AwaitingConfirmation','Completed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                sql: "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status = 'InProgress') OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status = 'Completed')))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory')");
        }
    }
}
