using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPersistedAdminSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_sessions",
                schema: "public",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("admin_sessions_pkey", x => x.session_id);
                    table.CheckConstraint("admin_sessions_valid_lifetime", "expires_at_utc > created_at_utc");
                    table.CheckConstraint("admin_sessions_valid_revocation", "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
                    table.ForeignKey(
                        name: "admin_sessions_user_fk",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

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

            migrationBuilder.Sql(AdminSessionSecuritySql.SecureSessions);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_sessions",
                schema: "public");
        }
    }
}
