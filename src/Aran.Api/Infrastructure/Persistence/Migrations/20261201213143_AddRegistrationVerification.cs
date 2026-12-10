using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRegistrationVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "mobile_number",
                schema: "public",
                table: "user_profiles",
                type: "text",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "privacy_accepted_at_utc",
                schema: "public",
                table: "user_profiles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "terms_accepted_at_utc",
                schema: "public",
                table: "user_profiles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "registration_otp_challenges",
                schema: "public",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    otp_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_registration_otp_challenges", x => x.user_id);
                    table.CheckConstraint("registration_otp_attempts_range", "failed_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("registration_otp_hash_length", "octet_length(otp_hash) = 32");
                    table.CheckConstraint("registration_otp_valid_expiry", "expires_at > created_at");
                    table.ForeignKey(
                        name: "FK_registration_otp_challenges_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                REVOKE ALL PRIVILEGES ON TABLE public.registration_otp_challenges FROM PUBLIC;
                DO $registration_otp_roles$
                DECLARE target_role text;
                BEGIN
                    FOREACH target_role IN ARRAY ARRAY['anon', 'authenticated', 'service_role']::text[]
                    LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.registration_otp_challenges FROM %I', target_role);
                        END IF;
                    END LOOP;
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'postgres') THEN
                        RAISE EXCEPTION 'Backend postgres role is required for registration OTP access.';
                    END IF;
                END
                $registration_otp_roles$;
                GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.registration_otp_challenges TO postgres;
                ALTER TABLE public.registration_otp_challenges ENABLE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "registration_otp_challenges",
                schema: "public");

            migrationBuilder.DropColumn(
                name: "mobile_number",
                schema: "public",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "privacy_accepted_at_utc",
                schema: "public",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "terms_accepted_at_utc",
                schema: "public",
                table: "user_profiles");
        }
    }
}
