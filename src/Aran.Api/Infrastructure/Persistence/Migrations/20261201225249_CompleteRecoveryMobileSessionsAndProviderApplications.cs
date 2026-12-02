using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteRecoveryMobileSessionsAndProviderApplications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "provider_description",
                schema: "public",
                table: "role_applications",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "provider_experience_years",
                schema: "public",
                table: "role_applications",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_service_area",
                schema: "public",
                table: "role_applications",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_specialization",
                schema: "public",
                table: "role_applications",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "mobile_sessions",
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
                    table.PrimaryKey("PK_mobile_sessions", x => x.session_id);
                    table.CheckConstraint("mobile_valid_expiry", "expires_at_utc > created_at_utc");
                    table.ForeignKey(
                        name: "FK_mobile_sessions_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "password_recovery_challenges",
                schema: "public",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    otp_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    consumed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_password_recovery_challenges", x => x.user_id);
                    table.CheckConstraint("recovery_attempts_range", "failed_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("recovery_hash_length", "length(otp_hash) = 32");
                    table.CheckConstraint("recovery_valid_expiry", "expires_at_utc > created_at_utc");
                    table.ForeignKey(
                        name: "FK_password_recovery_challenges_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "password_reset_tokens",
                schema: "public",
                columns: table => new
                {
                    token_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    consumed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_password_reset_tokens", x => x.token_id);
                    table.CheckConstraint("reset_valid_expiry", "expires_at_utc > created_at_utc");
                    table.ForeignKey(
                        name: "FK_password_reset_tokens_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mobile_refresh_tokens",
                schema: "public",
                columns: table => new
                {
                    token_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    consumed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mobile_refresh_tokens", x => x.token_id);
                    table.ForeignKey(
                        name: "FK_mobile_refresh_tokens_mobile_sessions_session_id",
                        column: x => x.session_id,
                        principalSchema: "public",
                        principalTable: "mobile_sessions",
                        principalColumn: "session_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_mobile_refresh_tokens_session_id",
                schema: "public",
                table: "mobile_refresh_tokens",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "IX_mobile_refresh_tokens_token_hash",
                schema: "public",
                table: "mobile_refresh_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mobile_sessions_user_id_revoked_at_utc",
                schema: "public",
                table: "mobile_sessions",
                columns: new[] { "user_id", "revoked_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_password_reset_tokens_token_hash",
                schema: "public",
                table: "password_reset_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_password_reset_tokens_user_id",
                schema: "public",
                table: "password_reset_tokens",
                column: "user_id");

            foreach (var table in new[] { "registration_otp_challenges", "password_recovery_challenges",
                "password_reset_tokens", "mobile_sessions", "mobile_refresh_tokens" })
                migrationBuilder.Sql(AuthenticationDataSecuritySql.Secure(table));

            migrationBuilder.Sql("""
                CREATE FUNCTION public.guard_provider_application_details() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    IF ROW(NEW.provider_specialization, NEW.provider_experience_years, NEW.provider_service_area, NEW.provider_description)
                        IS DISTINCT FROM ROW(OLD.provider_specialization, OLD.provider_experience_years, OLD.provider_service_area, OLD.provider_description) THEN
                        RAISE EXCEPTION 'Submitted professional information is immutable.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                REVOKE ALL ON FUNCTION public.guard_provider_application_details() FROM PUBLIC;
                CREATE TRIGGER trg_provider_application_details BEFORE UPDATE ON public.role_applications
                    FOR EACH ROW EXECUTE FUNCTION public.guard_provider_application_details();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Registration OTP security remains hardened on rollback.
            migrationBuilder.Sql("""
                DROP TRIGGER trg_provider_application_details ON public.role_applications;
                DROP FUNCTION public.guard_provider_application_details();
                """);
            migrationBuilder.DropTable(
                name: "mobile_refresh_tokens",
                schema: "public");

            migrationBuilder.DropTable(
                name: "password_recovery_challenges",
                schema: "public");

            migrationBuilder.DropTable(
                name: "password_reset_tokens",
                schema: "public");

            migrationBuilder.DropTable(
                name: "mobile_sessions",
                schema: "public");

            migrationBuilder.DropColumn(
                name: "provider_description",
                schema: "public",
                table: "role_applications");

            migrationBuilder.DropColumn(
                name: "provider_experience_years",
                schema: "public",
                table: "role_applications");

            migrationBuilder.DropColumn(
                name: "provider_service_area",
                schema: "public",
                table: "role_applications");

            migrationBuilder.DropColumn(
                name: "provider_specialization",
                schema: "public",
                table: "role_applications");
        }
    }
}
