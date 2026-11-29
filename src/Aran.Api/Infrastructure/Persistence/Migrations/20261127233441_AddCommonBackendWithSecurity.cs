using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommonBackendWithSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CommonBackendSecuritySql.Preconditions);

            migrationBuilder.CreateTable(
                name: "audit_logs",
                schema: "public",
                columns: table => new
                {
                    audit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    module = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    old_values = table.Column<string>(type: "jsonb", nullable: true),
                    new_values = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_logs", x => x.audit_id);
                    table.CheckConstraint("ck_audit_logs_action", "action IN ('Created', 'Updated', 'Deleted', 'StatusChanged', 'RoleAssigned', 'RoleRemoved')");
                    table.CheckConstraint("ck_audit_logs_entity_type", "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory')");
                    table.CheckConstraint("ck_audit_logs_module", "module IN ('Shared', 'NearFix', 'RescueLink')");
                });

            migrationBuilder.CreateTable(
                name: "notifications",
                schema: "public",
                columns: table => new
                {
                    notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    notification_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_read = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    read_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notifications", x => x.notification_id);
                    table.CheckConstraint("ck_notifications_message_non_empty", "btrim(message) <> ''");
                    table.CheckConstraint("ck_notifications_read_state", "(is_read = TRUE AND read_at IS NOT NULL) OR (is_read = FALSE AND read_at IS NULL)");
                    table.CheckConstraint("ck_notifications_title_non_empty", "btrim(title) <> ''");
                    table.CheckConstraint("ck_notifications_type_module", "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink')");
                    table.ForeignKey(
                        name: "fk_notifications_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "role_applications",
                schema: "public",
                columns: table => new
                {
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Pending"),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    review_notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    reviewed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_applications", x => x.application_id);
                    table.CheckConstraint("ck_role_applications_notes", "review_notes IS NULL OR (length(trim(review_notes)) > 0 AND length(review_notes) <= 1000)");
                    table.CheckConstraint("ck_role_applications_reason", "length(trim(reason)) > 0 AND length(reason) <= 1000");
                    table.CheckConstraint("ck_role_applications_review", "(status IN ('Pending', 'Withdrawn') AND reviewed_by IS NULL AND reviewed_at IS NULL AND review_notes IS NULL) OR (status IN ('Approved', 'Rejected') AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND (status <> 'Rejected' OR review_notes IS NOT NULL))");
                    table.CheckConstraint("ck_role_applications_reviewer", "reviewed_by IS NULL OR reviewed_by <> user_id");
                    table.CheckConstraint("ck_role_applications_status", "status IN ('Pending', 'Approved', 'Rejected', 'Withdrawn')");
                    table.CheckConstraint("ck_role_applications_timestamps", "updated_at >= created_at AND (reviewed_at IS NULL OR (reviewed_at >= created_at AND reviewed_at <= updated_at))");
                    table.ForeignKey(
                        name: "fk_role_applications_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "public",
                        principalTable: "roles",
                        principalColumn: "role_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_role_applications_users_reviewed_by",
                        column: x => x.reviewed_by,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_role_applications_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_actor_history",
                schema: "public",
                table: "audit_logs",
                columns: new[] { "actor_user_id", "created_at", "audit_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_entity_history",
                schema: "public",
                table: "audit_logs",
                columns: new[] { "entity_type", "entity_id", "created_at", "audit_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_history",
                schema: "public",
                table: "audit_logs",
                columns: new[] { "created_at", "audit_id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_module_history",
                schema: "public",
                table: "audit_logs",
                columns: new[] { "module", "created_at", "audit_id" });

            migrationBuilder.CreateIndex(
                name: "ix_notifications_user_history",
                schema: "public",
                table: "notifications",
                columns: new[] { "user_id", "created_at", "notification_id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_notifications_user_unread_history",
                schema: "public",
                table: "notifications",
                columns: new[] { "user_id", "is_read", "created_at", "notification_id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_role_applications_reviewed_by",
                schema: "public",
                table: "role_applications",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "ix_role_applications_role_id",
                schema: "public",
                table: "role_applications",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_role_applications_status_history",
                schema: "public",
                table: "role_applications",
                columns: new[] { "status", "created_at", "application_id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_role_applications_user_history",
                schema: "public",
                table: "role_applications",
                columns: new[] { "user_id", "created_at", "application_id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ux_role_applications_pending",
                schema: "public",
                table: "role_applications",
                columns: new[] { "user_id", "role_id" },
                unique: true,
                filter: "status = 'Pending'");

            // RLS denies direct client access; the existing postgres backend bypasses it.
            // Triggers still guard ordinary SQL from that backend, but owners/admins can
            // disable/drop triggers or tables. Per-request identity remains application-owned.
            migrationBuilder.Sql(CommonBackendSecuritySql.ProtectAuditHistory);
            migrationBuilder.Sql(CommonBackendSecuritySql.ProtectNotificationReadState);
            migrationBuilder.Sql(CommonBackendSecuritySql.ProtectRoleApplicationHistory);
            migrationBuilder.Sql(CommonBackendSecuritySql.RestrictDirectAccess);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // DESTRUCTIVE: drops all Common Backend history and notifications. Back up
            // and obtain explicit approval; ordinary DELETE/TRUNCATE guards do not block DDL.
            // Drop only migration-owned tables (and their dependent triggers/indexes),
            // then their functions, without CASCADE into unrelated objects.
            migrationBuilder.DropTable(
                name: "audit_logs",
                schema: "public");

            migrationBuilder.DropTable(
                name: "notifications",
                schema: "public");

            migrationBuilder.DropTable(
                name: "role_applications",
                schema: "public");

            migrationBuilder.Sql("DROP FUNCTION public.common_backend_reject_audit_mutation();");
            migrationBuilder.Sql("DROP FUNCTION public.common_backend_guard_role_application();");
            migrationBuilder.Sql("DROP FUNCTION public.common_backend_guard_notification_read_state();");
        }
    }
}
