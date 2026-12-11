using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NearFixBookingTimersAndCancellationRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.AddColumn<DateTime>(
                name: "no_response_notice_sent_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "request_sent_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "resend_count",
                schema: "nearfix",
                table: "bookings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "response_reminder_sent_at_utc",
                schema: "nearfix",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "booking_cancellation_requests",
                schema: "nearfix",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requester_role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    admin_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_cancellation_requests", x => x.request_id);
                    table.CheckConstraint("ck_booking_cancellation_requests_decision", "(status = 'Pending' AND decided_at_utc IS NULL AND decided_by_user_id IS NULL) OR (status IN ('Approved','Rejected') AND decided_at_utc IS NOT NULL AND decided_by_user_id IS NOT NULL AND admin_note IS NOT NULL AND length(trim(admin_note)) BETWEEN 3 AND 1000)");
                    table.CheckConstraint("ck_booking_cancellation_requests_reason", "length(trim(reason)) BETWEEN 3 AND 1000");
                    table.CheckConstraint("ck_booking_cancellation_requests_role", "requester_role IN ('Customer','Provider')");
                    table.CheckConstraint("ck_booking_cancellation_requests_status", "status IN ('Pending','Approved','Rejected')");
                    table.ForeignKey(
                        name: "FK_booking_cancellation_requests_bookings_booking_id",
                        column: x => x.booking_id,
                        principalSchema: "nearfix",
                        principalTable: "bookings",
                        principalColumn: "booking_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_booking_cancellation_requests_users_decided_by_user_id",
                        column: x => x.decided_by_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_booking_cancellation_requests_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished','NearFixComplaintSubmitted','NearFixComplaintUnderReview','NearFixComplaintResolved','NearFixComplaintRejected','NearFixBookingResponseReminder','NearFixBookingNoResponse','NearFixJobFollowUp','NearFixCancellationRequested','NearFixCancellationApproved','NearFixCancellationRejected') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_resend_count",
                schema: "nearfix",
                table: "bookings",
                sql: "resend_count BETWEEN 0 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge', 'SosRequest', 'EmergencyContact', 'BookingCancellationRequest')");

            migrationBuilder.CreateIndex(
                name: "IX_booking_cancellation_requests_decided_by_user_id",
                schema: "nearfix",
                table: "booking_cancellation_requests",
                column: "decided_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_booking_cancellation_requests_queue",
                schema: "nearfix",
                table: "booking_cancellation_requests",
                columns: new[] { "status", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_booking_cancellation_requests_requested_by_user_id",
                schema: "nearfix",
                table: "booking_cancellation_requests",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_booking_cancellation_requests_pending",
                schema: "nearfix",
                table: "booking_cancellation_requests",
                column: "booking_id",
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "booking_cancellation_requests",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_resend_count",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "no_response_notice_sent_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "request_sent_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "resend_count",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "response_reminder_sent_at_utc",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished','NearFixComplaintSubmitted','NearFixComplaintUnderReview','NearFixComplaintResolved','NearFixComplaintRejected') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge', 'SosRequest', 'EmergencyContact')");
        }
    }
}
