using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminRefreshRotation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_admin_sessions_expires_at_utc",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropIndex(
                name: "ix_admin_sessions_user_expiry_revocation",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "admin_sessions_valid_lifetime",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.RenameColumn(
                name: "expires_at_utc",
                schema: "public",
                table: "admin_sessions",
                newName: "last_activity_at_utc");

            migrationBuilder.AddColumn<DateTime>(
                name: "absolute_expires_at_utc",
                schema: "public",
                table: "admin_sessions",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "revocation_reason",
                schema: "public",
                table: "admin_sessions",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("UPDATE public.admin_sessions SET last_activity_at_utc = created_at_utc, absolute_expires_at_utc = created_at_utc + interval '24 hours', revocation_reason = CASE WHEN revoked_at_utc IS NULL THEN NULL ELSE 'legacy_revoked' END;");

            migrationBuilder.CreateTable(
                name: "admin_session_refresh_tokens",
                schema: "public",
                columns: table => new
                {
                    refresh_token_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character(64)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    consumed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("admin_session_refresh_tokens_pkey", x => x.refresh_token_id);
                    table.CheckConstraint("admin_session_refresh_tokens_valid_consumption", "consumed_at_utc IS NULL OR consumed_at_utc >= created_at_utc");
                    table.ForeignKey(
                        name: "admin_session_refresh_tokens_session_fk",
                        column: x => x.session_id,
                        principalSchema: "public",
                        principalTable: "admin_sessions",
                        principalColumn: "session_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_absolute_expires_at_utc",
                schema: "public",
                table: "admin_sessions",
                column: "absolute_expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_user_expiry_revocation",
                schema: "public",
                table: "admin_sessions",
                columns: new[] { "user_id", "absolute_expires_at_utc", "revoked_at_utc" });

            migrationBuilder.AddCheckConstraint(
                name: "admin_sessions_valid_lifetime",
                schema: "public",
                table: "admin_sessions",
                sql: "absolute_expires_at_utc > created_at_utc");

            migrationBuilder.AddCheckConstraint(
                name: "admin_sessions_valid_revocation_reason",
                schema: "public",
                table: "admin_sessions",
                sql: "(revoked_at_utc IS NULL) = (revocation_reason IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_admin_session_refresh_tokens_session_consumed",
                schema: "public",
                table: "admin_session_refresh_tokens",
                columns: new[] { "session_id", "consumed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_admin_session_refresh_tokens_token_hash",
                schema: "public",
                table: "admin_session_refresh_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.Sql(AdminSessionSecuritySql.SecureRefreshTokens);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_session_refresh_tokens",
                schema: "public");

            migrationBuilder.DropIndex(
                name: "ix_admin_sessions_absolute_expires_at_utc",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropIndex(
                name: "ix_admin_sessions_user_expiry_revocation",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "admin_sessions_valid_lifetime",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "admin_sessions_valid_revocation_reason",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropColumn(
                name: "absolute_expires_at_utc",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.DropColumn(
                name: "revocation_reason",
                schema: "public",
                table: "admin_sessions");

            migrationBuilder.RenameColumn(
                name: "last_activity_at_utc",
                schema: "public",
                table: "admin_sessions",
                newName: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_expires_at_utc",
                schema: "public",
                table: "admin_sessions",
                column: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_user_expiry_revocation",
                schema: "public",
                table: "admin_sessions",
                columns: new[] { "user_id", "expires_at_utc", "revoked_at_utc" });

            migrationBuilder.AddCheckConstraint(
                name: "admin_sessions_valid_lifetime",
                schema: "public",
                table: "admin_sessions",
                sql: "expires_at_utc > created_at_utc");
        }
    }
}
