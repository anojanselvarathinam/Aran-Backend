using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.CreateTable(
                name: "job_ratings",
                schema: "nearfix",
                columns: table => new
                {
                    rating_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    stars = table.Column<int>(type: "integer", nullable: false),
                    review_text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    published_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    moderation_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reported_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reported_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    report_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_ratings", x => x.rating_id);
                    table.CheckConstraint("ck_job_rating_direction", "direction IN ('CustomerToProvider','ProviderToCustomer')");
                    table.CheckConstraint("ck_job_rating_distinct_users", "reviewer_user_id <> reviewed_user_id");
                    table.CheckConstraint("ck_job_rating_moderation", "moderation_status IN ('Clear','Reported','Hidden')");
                    table.CheckConstraint("ck_job_rating_stars", "stars BETWEEN 1 AND 5");
                    table.CheckConstraint("ck_job_rating_text", "review_text IS NULL OR char_length(review_text) BETWEEN 1 AND 2000");
                    table.ForeignKey(
                        name: "FK_job_ratings_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_rating_moderation",
                schema: "nearfix",
                columns: table => new
                {
                    moderation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rating_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    new_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_rating_moderation", x => x.moderation_id);
                    table.ForeignKey(
                        name: "FK_job_rating_moderation_job_ratings_rating_id",
                        column: x => x.rating_id,
                        principalSchema: "nearfix",
                        principalTable: "job_ratings",
                        principalColumn: "rating_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished') AND module = 'NearFix')");

            migrationBuilder.CreateIndex(
                name: "IX_job_rating_moderation_rating_id_created_at_utc",
                schema: "nearfix",
                table: "job_rating_moderation",
                columns: new[] { "rating_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_job_ratings_job_id_direction",
                schema: "nearfix",
                table: "job_ratings",
                columns: new[] { "job_id", "direction" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_job_ratings_provider_id_direction_published_at_utc_moderati~",
                schema: "nearfix",
                table: "job_ratings",
                columns: new[] { "provider_id", "direction", "published_at_utc", "moderation_status" });

            migrationBuilder.CreateIndex(
                name: "IX_job_ratings_reviewed_user_id_direction_published_at_utc_mod~",
                schema: "nearfix",
                table: "job_ratings",
                columns: new[] { "reviewed_user_id", "direction", "published_at_utc", "moderation_status" });

            migrationBuilder.Sql("""
                ALTER TABLE nearfix.job_ratings ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.job_rating_moderation ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON nearfix.job_ratings, nearfix.job_rating_moderation FROM PUBLIC;
                CREATE FUNCTION nearfix.guard_rating_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Rating history cannot be deleted.' USING ERRCODE = '42501';
                    END IF;
                    IF TG_TABLE_NAME = 'job_rating_moderation' THEN
                        RAISE EXCEPTION 'Moderation history cannot be changed.' USING ERRCODE = '42501';
                    END IF;
                    IF (NEW.rating_id, NEW.job_id, NEW.reviewer_user_id, NEW.reviewed_user_id,
                        NEW.provider_id, NEW.direction, NEW.stars, NEW.review_text, NEW.submitted_at_utc)
                       IS DISTINCT FROM
                       (OLD.rating_id, OLD.job_id, OLD.reviewer_user_id, OLD.reviewed_user_id,
                        OLD.provider_id, OLD.direction, OLD.stars, OLD.review_text, OLD.submitted_at_utc)
                       OR (OLD.published_at_utc IS NOT NULL AND
                           NEW.published_at_utc IS DISTINCT FROM OLD.published_at_utc) THEN
                        RAISE EXCEPTION 'Submitted rating cannot be changed.' USING ERRCODE = '42501';
                    END IF;
                    RETURN NEW;
                END $body$;
                CREATE TRIGGER trg_rating_guard BEFORE UPDATE OR DELETE ON nearfix.job_ratings
                    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_rating_history();
                CREATE TRIGGER trg_rating_moderation_guard BEFORE UPDATE OR DELETE ON nearfix.job_rating_moderation
                    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_rating_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $guard$ BEGIN RAISE EXCEPTION 'Rating history is retained; rollback requires separate review.'; END $guard$;");
            migrationBuilder.DropTable(
                name: "job_rating_moderation",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "job_ratings",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded') AND module = 'NearFix')");
        }
    }
}
