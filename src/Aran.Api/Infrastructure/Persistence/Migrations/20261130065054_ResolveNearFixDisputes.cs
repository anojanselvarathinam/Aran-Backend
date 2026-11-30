using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResolveNearFixDisputes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_notifications_nearfix_event",
                schema: "public",
                table: "notifications");

            migrationBuilder.AddColumn<Guid>(
                name: "event_id", schema: "public", table: "notifications",
                type: "uuid", nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_notifications_nearfix_event", schema: "public", table: "notifications",
                columns: new[] { "user_id", "notification_type", "reference_id" }, unique: true,
                filter: "reference_id IS NOT NULL AND event_id IS NULL AND notification_type LIKE 'NearFix%'");

            migrationBuilder.CreateIndex(
                name: "ux_notifications_nearfix_attempt", schema: "public", table: "notifications",
                columns: new[] { "user_id", "notification_type", "event_id" }, unique: true,
                filter: "event_id IS NOT NULL AND notification_type LIKE 'NearFix%'");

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
                name: "ck_jobs_timestamps",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropIndex(
                name: "ux_job_status_history_transition",
                schema: "nearfix",
                table: "job_status_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history");

            migrationBuilder.DropIndex(
                name: "IX_completion_reviews_job_id_source",
                schema: "nearfix",
                table: "completion_reviews");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_lifecycle",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_status",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_booking_status_history_status",
                schema: "nearfix",
                table: "booking_status_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.AddColumn<DateTime>(
                name: "admin_verified_at_utc",
                schema: "nearfix",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "admin_verified_by_user_id",
                schema: "nearfix",
                table: "jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "terminated_at_utc",
                schema: "nearfix",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terminated_by_user_id",
                schema: "nearfix",
                table: "jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "terminated_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "job_issues",
                schema: "nearfix",
                columns: table => new
                {
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    reported_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reported_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_issues", x => x.issue_id);
                    table.CheckConstraint("ck_job_issues_category", "category IN ('ProviderLeft','WorkIncomplete','ProviderNotResponding','Other')");
                    table.CheckConstraint("ck_job_issues_description", "length(trim(description)) BETWEEN 3 AND 2000");
                    table.ForeignKey(
                        name: "FK_job_issues_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_resolutions",
                schema: "nearfix",
                columns: table => new
                {
                    resolution_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    evidence_summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_resolutions", x => x.resolution_id);
                    table.CheckConstraint("ck_job_resolutions_evidence", "(outcome <> 'VerifiedCompletion' AND (evidence_summary IS NULL OR length(trim(evidence_summary)) BETWEEN 3 AND 2000)) OR (outcome = 'VerifiedCompletion' AND evidence_summary IS NOT NULL AND length(trim(evidence_summary)) BETWEEN 3 AND 2000)");
                    table.CheckConstraint("ck_job_resolutions_outcome", "outcome IN ('ResumeWork','VerifiedCompletion','TerminateIncomplete','ContinueInvestigation')");
                    table.CheckConstraint("ck_job_resolutions_reason", "length(trim(reason)) BETWEEN 3 AND 2000");
                    table.ForeignKey(
                        name: "FK_job_resolutions_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs",
                sql: "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Disputed' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND ((confirmed_at_utc IS NOT NULL AND admin_verified_at_utc IS NULL AND admin_verified_by_user_id IS NULL) OR (confirmed_at_utc IS NULL AND admin_verified_at_utc IS NOT NULL AND admin_verified_by_user_id IS NOT NULL))) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Terminated' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NOT NULL AND terminated_by_user_id IS NOT NULL AND admin_verified_at_utc IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs",
                sql: "status IN ('Pending','InProgress','AwaitingConfirmation','Disputed','Completed','Cancelled','Terminated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_timestamps",
                schema: "nearfix",
                table: "jobs",
                sql: "updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc) AND (admin_verified_at_utc IS NULL OR admin_verified_at_utc >= started_at_utc) AND (terminated_at_utc IS NULL OR terminated_at_utc >= started_at_utc)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                sql: "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status IN ('AwaitingConfirmation','Disputed')) OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed','Terminated')) OR (previous_status = 'Disputed' AND new_status IN ('InProgress','Completed','Terminated'))))");

            migrationBuilder.CreateIndex(
                name: "IX_completion_reviews_job_id_created_at_utc",
                schema: "nearfix",
                table: "completion_reviews",
                columns: new[] { "job_id", "created_at_utc" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_lifecycle",
                schema: "nearfix",
                table: "bookings",
                sql: "(status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL AND terminated_at_utc IS NULL) OR (status = 'Terminated' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_status",
                schema: "nearfix",
                table: "bookings",
                sql: "status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_booking_status_history_status",
                schema: "nearfix",
                table: "booking_status_history",
                sql: "new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution')");

            migrationBuilder.CreateIndex(
                name: "IX_job_issues_job_id_reported_at_utc_issue_id",
                schema: "nearfix",
                table: "job_issues",
                columns: new[] { "job_id", "reported_at_utc", "issue_id" });

            migrationBuilder.CreateIndex(
                name: "IX_job_resolutions_job_id_created_at_utc_resolution_id",
                schema: "nearfix",
                table: "job_resolutions",
                columns: new[] { "job_id", "created_at_utc", "resolution_id" });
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
                            OR NEW.updated_at_utc <= OLD.updated_at_utc
                            OR (OLD.started_at_utc IS NOT NULL AND NEW.started_at_utc IS DISTINCT FROM OLD.started_at_utc)
                            OR (OLD.confirmed_at_utc IS NOT NULL AND NEW.confirmed_at_utc IS DISTINCT FROM OLD.confirmed_at_utc)
                            OR (OLD.cancelled_at_utc IS NOT NULL AND NEW.cancelled_at_utc IS DISTINCT FROM OLD.cancelled_at_utc)
                            OR (OLD.terminated_at_utc IS NOT NULL AND NEW.terminated_at_utc IS DISTINCT FROM OLD.terminated_at_utc)
                            OR (OLD.admin_verified_at_utc IS NOT NULL AND NEW.admin_verified_at_utc IS DISTINCT FROM OLD.admin_verified_at_utc)
                            OR (NOT (OLD.status = 'Disputed' AND NEW.status = 'InProgress')
                                AND OLD.work_completed_at_utc IS NOT NULL
                                AND NEW.work_completed_at_utc IS DISTINCT FROM OLD.work_completed_at_utc)
                            OR NOT ((OLD.status = 'Pending' AND NEW.status IN ('InProgress','Cancelled'))
                                OR (OLD.status = 'InProgress' AND NEW.status IN ('AwaitingConfirmation','Disputed'))
                                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status IN ('Completed','Disputed','Terminated'))
                                OR (OLD.status = 'Disputed' AND NEW.status IN ('InProgress','Completed','Terminated'))) THEN
                            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END $body$;

                CREATE OR REPLACE FUNCTION nearfix.require_integrated_job_state() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id AND b.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Cancelled job requires cancelled booking.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW.status = 'Terminated' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id AND b.status = 'Terminated') THEN
                        RAISE EXCEPTION 'Terminated job requires terminated booking.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW.status = 'InProgress' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.start_work_requests r WHERE r.job_id = NEW.job_id AND r.status = 'Approved') THEN
                        RAISE EXCEPTION 'Job start requires customer-approved request.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;

                CREATE OR REPLACE FUNCTION nearfix.require_cancelled_booking_job() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF OLD.status = 'Accepted' AND NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id AND j.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Accepted booking cancellation requires cancelled job.' USING ERRCODE = '23514';
                    END IF;
                    IF OLD.status = 'Accepted' AND NEW.status = 'Terminated' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id AND j.status = 'Terminated') THEN
                        RAISE EXCEPTION 'Accepted booking termination requires terminated job.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;

                ALTER TABLE nearfix.job_issues ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.job_resolutions ENABLE ROW LEVEL SECURITY;
                CREATE FUNCTION nearfix.reject_job_case_mutation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    RAISE EXCEPTION 'Job issue and resolution records are append-only.' USING ERRCODE = '42501';
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_job_case_mutation() FROM PUBLIC;
                CREATE TRIGGER trg_job_issues_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_issues
                    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_job_case_mutation();
                CREATE TRIGGER trg_job_resolutions_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_resolutions
                    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_job_case_mutation();
                REVOKE ALL ON TABLE nearfix.job_issues, nearfix.job_resolutions FROM PUBLIC;
                DO $access$ DECLARE role_name text; BEGIN
                    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
                            EXECUTE format('REVOKE ALL ON TABLE nearfix.job_issues, nearfix.job_resolutions FROM %I', role_name);
                        END IF;
                    END LOOP;
                END $access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $guard$ BEGIN
                    IF EXISTS (SELECT 1 FROM nearfix.job_issues)
                        OR EXISTS (SELECT 1 FROM nearfix.job_resolutions)
                        OR EXISTS (SELECT 1 FROM public.notifications WHERE event_id IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM nearfix.jobs WHERE status = 'Terminated' OR admin_verified_at_utc IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM nearfix.bookings WHERE status = 'Terminated') THEN
                        RAISE EXCEPTION 'Cannot downgrade while job dispute resolution history exists.';
                    END IF;
                END $guard$;
                DROP TRIGGER trg_job_issues_append_only ON nearfix.job_issues;
                DROP TRIGGER trg_job_resolutions_append_only ON nearfix.job_resolutions;
                DROP FUNCTION nearfix.reject_job_case_mutation();
                """);
            migrationBuilder.DropIndex(
                name: "ux_notifications_nearfix_attempt", schema: "public", table: "notifications");
            migrationBuilder.DropIndex(
                name: "ux_notifications_nearfix_event", schema: "public", table: "notifications");
            migrationBuilder.DropColumn(
                name: "event_id", schema: "public", table: "notifications");
            migrationBuilder.CreateIndex(
                name: "ux_notifications_nearfix_event", schema: "public", table: "notifications",
                columns: new[] { "user_id", "notification_type", "reference_id" }, unique: true,
                filter: "reference_id IS NOT NULL AND notification_type LIKE 'NearFix%'");
            migrationBuilder.DropTable(
                name: "job_issues",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "job_resolutions",
                schema: "nearfix");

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
                name: "ck_jobs_timestamps",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history");

            migrationBuilder.DropIndex(
                name: "IX_completion_reviews_job_id_created_at_utc",
                schema: "nearfix",
                table: "completion_reviews");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_lifecycle",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_status",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_booking_status_history_status",
                schema: "nearfix",
                table: "booking_status_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "admin_verified_at_utc",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "admin_verified_by_user_id",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "terminated_at_utc",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "terminated_by_user_id",
                schema: "nearfix",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "terminated_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_lifecycle",
                schema: "nearfix",
                table: "jobs",
                sql: "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status IN ('AwaitingConfirmation','Disputed') AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL AND cancelled_at_utc IS NULL) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_status",
                schema: "nearfix",
                table: "jobs",
                sql: "status IN ('Pending','InProgress','AwaitingConfirmation','Disputed','Completed','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_timestamps",
                schema: "nearfix",
                table: "jobs",
                sql: "updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc)");

            migrationBuilder.CreateIndex(
                name: "ux_job_status_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                columns: new[] { "job_id", "new_status" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                sql: "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed'))))");

            migrationBuilder.CreateIndex(
                name: "IX_completion_reviews_job_id_source",
                schema: "nearfix",
                table: "completion_reviews",
                columns: new[] { "job_id", "source" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_lifecycle",
                schema: "nearfix",
                table: "bookings",
                sql: "(status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_status",
                schema: "nearfix",
                table: "bookings",
                sql: "status IN ('Pending','Accepted','Rejected','Cancelled','Expired')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_booking_status_history_status",
                schema: "nearfix",
                table: "booking_status_history",
                sql: "new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting')");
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
                                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status IN ('Completed','Disputed'))) THEN
                            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END $body$;
                CREATE OR REPLACE FUNCTION nearfix.require_integrated_job_state() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id AND b.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Cancelled job requires cancelled booking.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW.status = 'InProgress' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.start_work_requests r WHERE r.job_id = NEW.job_id AND r.status = 'Approved') THEN
                        RAISE EXCEPTION 'Job start requires customer-approved request.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                CREATE OR REPLACE FUNCTION nearfix.require_cancelled_booking_job() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF OLD.status = 'Accepted' AND NEW.status = 'Cancelled' AND NOT EXISTS
                        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id AND j.status = 'Cancelled') THEN
                        RAISE EXCEPTION 'Accepted booking cancellation requires cancelled job.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                """);
        }
    }
}
