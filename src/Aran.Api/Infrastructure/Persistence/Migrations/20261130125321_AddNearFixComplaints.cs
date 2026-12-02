using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixComplaints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type", schema: "public", table: "audit_logs");
            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.CreateTable(
                name: "complaints",
                schema: "nearfix",
                columns: table => new
                {
                    complaint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    complainant_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    complainant_role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    related_job_issue_id = table.Column<Guid>(type: "uuid", nullable: true),
                    related_rating_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    final_response = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_complaints", x => x.complaint_id);
                    table.CheckConstraint("ck_complaints_category", "category IN ('PaymentIssue','CommissionIssue','UserBehaviour','FraudReport','TechnicalIssue','AccountIssue','Other')");
                    table.CheckConstraint("ck_complaints_description", "length(trim(description)) BETWEEN 3 AND 4000");
                    table.CheckConstraint("ck_complaints_final_response", "(status IN ('Pending','UnderReview') AND final_response IS NULL) OR (status IN ('Resolved','Rejected') AND final_response IS NOT NULL AND length(trim(final_response)) BETWEEN 3 AND 2000)");
                    table.CheckConstraint("ck_complaints_references", "(related_job_issue_id IS NULL AND related_rating_id IS NULL) OR (job_id IS NOT NULL AND NOT (related_job_issue_id IS NOT NULL AND related_rating_id IS NOT NULL))");
                    table.CheckConstraint("ck_complaints_role", "complainant_role IN ('Customer','Provider')");
                    table.CheckConstraint("ck_complaints_status", "status IN ('Pending','UnderReview','Resolved','Rejected')");
                    table.ForeignKey(
                        name: "FK_complaints_job_issues_related_job_issue_id",
                        column: x => x.related_job_issue_id,
                        principalSchema: "nearfix",
                        principalTable: "job_issues",
                        principalColumn: "issue_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_complaints_job_ratings_related_rating_id",
                        column: x => x.related_rating_id,
                        principalSchema: "nearfix",
                        principalTable: "job_ratings",
                        principalColumn: "rating_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_complaints_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_complaints_users_complainant_user_id",
                        column: x => x.complainant_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "complaint_history",
                schema: "nearfix",
                columns: table => new
                {
                    history_id = table.Column<Guid>(type: "uuid", nullable: false),
                    complaint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    new_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    admin_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    user_response = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_complaint_history", x => x.history_id);
                    table.CheckConstraint("ck_complaint_history_reason", "(new_status IN ('Pending','UnderReview') AND admin_reason IS NULL AND user_response IS NULL) OR (new_status IN ('Resolved','Rejected') AND admin_reason IS NOT NULL AND length(trim(admin_reason)) BETWEEN 3 AND 2000 AND user_response IS NOT NULL AND length(trim(user_response)) BETWEEN 3 AND 2000)");
                    table.CheckConstraint("ck_complaint_history_status", "new_status IN ('Pending','UnderReview','Resolved','Rejected') AND (previous_status IS NULL OR previous_status IN ('Pending','UnderReview'))");
                    table.ForeignKey(
                        name: "FK_complaint_history_complaints_complaint_id",
                        column: x => x.complaint_id,
                        principalSchema: "nearfix",
                        principalTable: "complaints",
                        principalColumn: "complaint_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_complaint_history_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type", schema: "public", table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished','NearFixComplaintSubmitted','NearFixComplaintUnderReview','NearFixComplaintResolved','NearFixComplaintRejected') AND module = 'NearFix')");

            migrationBuilder.CreateIndex(
                name: "IX_complaint_history_actor_user_id",
                schema: "nearfix",
                table: "complaint_history",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_complaint_history_complaint_id_created_at_utc_history_id",
                schema: "nearfix",
                table: "complaint_history",
                columns: new[] { "complaint_id", "created_at_utc", "history_id" });

            migrationBuilder.CreateIndex(
                name: "IX_complaints_complainant_user_id_created_at_utc_complaint_id",
                schema: "nearfix",
                table: "complaints",
                columns: new[] { "complainant_user_id", "created_at_utc", "complaint_id" });

            migrationBuilder.CreateIndex(
                name: "IX_complaints_complainant_user_id_idempotency_key",
                schema: "nearfix",
                table: "complaints",
                columns: new[] { "complainant_user_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_complaints_job_id",
                schema: "nearfix",
                table: "complaints",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_complaints_related_job_issue_id",
                schema: "nearfix",
                table: "complaints",
                column: "related_job_issue_id");

            migrationBuilder.CreateIndex(
                name: "IX_complaints_related_rating_id",
                schema: "nearfix",
                table: "complaints",
                column: "related_rating_id");

            migrationBuilder.CreateIndex(
                name: "IX_complaints_status_category_complainant_role_created_at_utc",
                schema: "nearfix",
                table: "complaints",
                columns: new[] { "status", "category", "complainant_role", "created_at_utc" });

            migrationBuilder.Sql("""
                ALTER TABLE nearfix.complaints ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.complaint_history ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON nearfix.complaints, nearfix.complaint_history FROM PUBLIC;
                CREATE FUNCTION nearfix.guard_complaint_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Complaint history cannot be deleted.' USING ERRCODE = '42501';
                    END IF;
                    IF TG_TABLE_NAME = 'complaint_history' THEN
                        RAISE EXCEPTION 'Complaint history cannot be changed.' USING ERRCODE = '42501';
                    END IF;
                    IF (NEW.complaint_id, NEW.complainant_user_id, NEW.idempotency_key,
                        NEW.complainant_role, NEW.category, NEW.description, NEW.job_id,
                        NEW.related_job_issue_id, NEW.related_rating_id, NEW.created_at_utc)
                       IS DISTINCT FROM
                       (OLD.complaint_id, OLD.complainant_user_id, OLD.idempotency_key,
                        OLD.complainant_role, OLD.category, OLD.description, OLD.job_id,
                        OLD.related_job_issue_id, OLD.related_rating_id, OLD.created_at_utc) THEN
                        RAISE EXCEPTION 'Original complaint content cannot be changed.' USING ERRCODE = '42501';
                    END IF;
                    IF NOT ((OLD.status = 'Pending' AND NEW.status = 'UnderReview') OR
                        (OLD.status = 'UnderReview' AND NEW.status IN ('Resolved','Rejected'))) THEN
                        RAISE EXCEPTION 'Invalid complaint status transition.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                CREATE TRIGGER trg_complaint_guard BEFORE UPDATE OR DELETE ON nearfix.complaints
                    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_complaint_history();
                CREATE TRIGGER trg_complaint_history_guard BEFORE UPDATE OR DELETE ON nearfix.complaint_history
                    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_complaint_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $guard$ BEGIN RAISE EXCEPTION 'Complaint history is retained; rollback requires separate review.'; END $guard$;");
            migrationBuilder.DropTable(
                name: "complaint_history",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "complaints",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished') AND module = 'NearFix')");
        }
    }
}
