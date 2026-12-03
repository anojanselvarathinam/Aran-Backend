using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailOtpChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_otp_challenges",
                schema: "public",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    otp_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_email_otp_challenges", x => x.user_id);
                    table.CheckConstraint("ck_email_otp_challenges_consumed_at_after_creation", "consumed_at IS NULL OR consumed_at >= created_at");
                    table.CheckConstraint("ck_email_otp_challenges_expiry_after_creation", "expires_at > created_at");
                    table.CheckConstraint("ck_email_otp_challenges_failed_attempts_range", "failed_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("ck_email_otp_challenges_otp_hash_length", "octet_length(otp_hash) = 32");
                    table.CheckConstraint("ck_email_otp_challenges_sent_at_after_creation", "sent_at IS NULL OR sent_at >= created_at");
                    table.ForeignKey(
                        name: "FK_email_otp_challenges_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_otp_challenges",
                schema: "public");
        }
    }
}
