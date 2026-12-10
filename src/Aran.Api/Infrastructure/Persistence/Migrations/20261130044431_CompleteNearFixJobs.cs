using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteNearFixJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_jobs_one_active_provider",
                schema: "nearfix",
                table: "jobs");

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

            migrationBuilder.CreateTable(
                name: "arrival_reports",
                schema: "nearfix",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: false),
                    longitude = table.Column<double>(type: "double precision", nullable: false),
                    reported_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    dispute_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_arrival_reports", x => x.report_id);
                    table.CheckConstraint("ck_arrival_report_coordinates", "latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180");
                    table.CheckConstraint("ck_arrival_report_decision", "(status = 'Pending' AND decided_by_user_id IS NULL AND decided_at_utc IS NULL AND dispute_reason IS NULL) OR (status = 'Confirmed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND dispute_reason IS NULL) OR (status = 'Disputed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND length(trim(dispute_reason)) BETWEEN 3 AND 1000)");
                    table.ForeignKey(
                        name: "FK_arrival_reports_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "completion_reviews",
                schema: "nearfix",
                columns: table => new
                {
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    customer_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reviewed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    admin_note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_completion_reviews", x => x.review_id);
                    table.CheckConstraint("ck_completion_review_source", "source IN ('CustomerRejection','NoConfirmation') AND (source <> 'CustomerRejection' OR length(trim(customer_reason)) BETWEEN 3 AND 1000)");
                    table.CheckConstraint("ck_completion_review_status", "(status = 'Open' AND reviewed_by_user_id IS NULL AND reviewed_at_utc IS NULL AND admin_note IS NULL) OR (status = 'Reviewed' AND reviewed_by_user_id IS NOT NULL AND reviewed_at_utc IS NOT NULL AND length(trim(admin_note)) BETWEEN 3 AND 2000)");
                    table.ForeignKey(
                        name: "FK_completion_reviews_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_jobs_one_active_provider",
                schema: "nearfix",
                table: "jobs",
                column: "provider_id",
                unique: true,
                filter: "status IN ('Pending','InProgress','AwaitingConfirmation','Disputed')");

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
                name: "ck_job_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                sql: "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed'))))");

            migrationBuilder.CreateIndex(
                name: "IX_arrival_reports_job_id",
                schema: "nearfix",
                table: "arrival_reports",
                column: "job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_completion_reviews_job_id_source",
                schema: "nearfix",
                table: "completion_reviews",
                columns: new[] { "job_id", "source" },
                unique: true);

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

                ALTER TABLE nearfix.arrival_reports ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.completion_reviews ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON TABLE nearfix.arrival_reports, nearfix.completion_reviews FROM PUBLIC;
                DO $access$ DECLARE role_name text; BEGIN
                    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
                            EXECUTE format('REVOKE ALL ON TABLE nearfix.arrival_reports, nearfix.completion_reviews FROM %I', role_name);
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
                    IF EXISTS (SELECT 1 FROM nearfix.arrival_reports)
                        OR EXISTS (SELECT 1 FROM nearfix.completion_reviews)
                        OR EXISTS (SELECT 1 FROM nearfix.jobs WHERE status = 'Disputed')
                        OR EXISTS (SELECT 1 FROM nearfix.job_status_history WHERE new_status = 'Disputed') THEN
                        RAISE EXCEPTION 'Cannot downgrade while disputed job history exists.';
                    END IF;
                END $guard$;
                """);
            migrationBuilder.DropTable(
                name: "arrival_reports",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "completion_reviews",
                schema: "nearfix");

            migrationBuilder.DropIndex(
                name: "ux_jobs_one_active_provider",
                schema: "nearfix",
                table: "jobs");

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

            migrationBuilder.CreateIndex(
                name: "ux_jobs_one_active_provider",
                schema: "nearfix",
                table: "jobs",
                column: "provider_id",
                unique: true,
                filter: "status IN ('Pending','InProgress','AwaitingConfirmation')");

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
                """);
        }
    }
}
