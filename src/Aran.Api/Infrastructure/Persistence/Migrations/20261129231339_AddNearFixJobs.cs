using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(NearFixJobSecuritySql.Preflight);
            migrationBuilder.DropIndex(
                name: "ux_bookings_one_active_provider",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_bookings_booking_id_provider_id",
                schema: "nearfix",
                table: "bookings",
                columns: new[] { "booking_id", "provider_id" });

            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "nearfix",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    work_completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    confirmed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.job_id);
                    table.CheckConstraint("ck_jobs_lifecycle", "(status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL)");
                    table.CheckConstraint("ck_jobs_status", "status IN ('Pending','InProgress','AwaitingConfirmation','Completed')");
                    table.CheckConstraint("ck_jobs_timestamps", "updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc)");
                    table.ForeignKey(
                        name: "FK_jobs_bookings_booking_id_provider_id",
                        columns: x => new { x.booking_id, x.provider_id },
                        principalSchema: "nearfix",
                        principalTable: "bookings",
                        principalColumns: new[] { "booking_id", "provider_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_status_history",
                schema: "nearfix",
                columns: table => new
                {
                    history_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    new_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_status_history", x => x.history_id);
                    table.CheckConstraint("ck_job_history_transition", "(previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status = 'InProgress') OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status = 'Completed')))");
                    table.ForeignKey(
                        name: "FK_job_status_history_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_job_status_history_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_status_history_actor_user_id",
                schema: "nearfix",
                table: "job_status_history",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_job_status_history_job",
                schema: "nearfix",
                table: "job_status_history",
                columns: new[] { "job_id", "created_at_utc", "history_id" });

            migrationBuilder.CreateIndex(
                name: "ux_job_status_history_transition",
                schema: "nearfix",
                table: "job_status_history",
                columns: new[] { "job_id", "new_status" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_jobs_booking_id_provider_id",
                schema: "nearfix",
                table: "jobs",
                columns: new[] { "booking_id", "provider_id" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_provider_history",
                schema: "nearfix",
                table: "jobs",
                columns: new[] { "provider_id", "created_at_utc", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ux_jobs_booking",
                schema: "nearfix",
                table: "jobs",
                column: "booking_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_jobs_one_active_provider",
                schema: "nearfix",
                table: "jobs",
                column: "provider_id",
                unique: true,
                filter: "status IN ('Pending','InProgress','AwaitingConfirmation')");
            migrationBuilder.Sql(NearFixJobSecuritySql.AdoptAcceptedBookings);
            migrationBuilder.Sql(NearFixJobSecuritySql.ProtectHistory);
            migrationBuilder.Sql(NearFixJobSecuritySql.GuardLifecycle);
            migrationBuilder.Sql(NearFixJobSecuritySql.RestrictAccess);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(NearFixJobSecuritySql.DownPreflight);
            migrationBuilder.DropTable(
                name: "job_status_history",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "jobs",
                schema: "nearfix");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_bookings_booking_id_provider_id",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.CreateIndex(
                name: "ux_bookings_one_active_provider",
                schema: "nearfix",
                table: "bookings",
                column: "provider_id",
                unique: true,
                filter: "status = 'Accepted'");
            migrationBuilder.Sql(NearFixJobSecuritySql.DropFunctions);
        }
    }
}
