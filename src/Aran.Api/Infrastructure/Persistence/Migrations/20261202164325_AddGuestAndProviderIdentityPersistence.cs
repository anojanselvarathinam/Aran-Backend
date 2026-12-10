using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGuestAndProviderIdentityPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "guest_accounts",
                schema: "public",
                columns: table => new
                {
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    used_requests = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    converted_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    converted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_accounts", x => x.guest_id);
                    table.CheckConstraint("guest_conversion_pair", "(converted_user_id IS NULL) = (converted_at_utc IS NULL)");
                    table.CheckConstraint("guest_quota_range", "used_requests BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_guest_accounts_users_converted_user_id",
                        column: x => x.converted_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "provider_identity_cases",
                schema: "public",
                columns: table => new
                {
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    front_storage_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    back_storage_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    front_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    back_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    front_content_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    back_content_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    front_uploaded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    back_uploaded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    review_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_identity_cases", x => x.application_id);
                    table.CheckConstraint("provider_identity_review_pair", "(reviewed_by IS NULL) = (reviewed_at_utc IS NULL)");
                    table.CheckConstraint("provider_identity_status", "status IN ('Draft','Submitted','CorrectionRequired','Approved','Rejected')");
                    table.CheckConstraint("provider_identity_submission", "status NOT IN ('Submitted','Approved','Rejected') OR (front_storage_key IS NOT NULL AND back_storage_key IS NOT NULL AND submitted_at_utc IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_provider_identity_cases_role_applications_application_id",
                        column: x => x.application_id,
                        principalSchema: "public",
                        principalTable: "role_applications",
                        principalColumn: "application_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_provider_identity_cases_users_reviewed_by",
                        column: x => x.reviewed_by,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_provider_identity_cases_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guest_locations",
                schema: "public",
                columns: table => new
                {
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_reference = table.Column<Guid>(type: "uuid", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: false),
                    longitude = table.Column<double>(type: "double precision", nullable: false),
                    accuracy_meters = table.Column<double>(type: "double precision", nullable: false),
                    captured_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    received_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_locations", x => x.location_id);
                    table.CheckConstraint("guest_location_coordinates", "latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180 AND accuracy_meters >= 0 AND accuracy_meters <= 100000");
                    table.ForeignKey(
                        name: "FK_guest_locations_guest_accounts_guest_id",
                        column: x => x.guest_id,
                        principalSchema: "public",
                        principalTable: "guest_accounts",
                        principalColumn: "guest_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "guest_request_usage",
                schema: "public",
                columns: table => new
                {
                    usage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    feature = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    accepted_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    counts_toward_quota = table.Column<bool>(type: "boolean", nullable: false),
                    accepted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_request_usage", x => x.usage_id);
                    table.ForeignKey(
                        name: "FK_guest_request_usage_guest_accounts_guest_id",
                        column: x => x.guest_id,
                        principalSchema: "public",
                        principalTable: "guest_accounts",
                        principalColumn: "guest_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "guest_sessions",
                schema: "public",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_sessions", x => x.session_id);
                    table.CheckConstraint("guest_session_expiry", "expires_at_utc > created_at_utc");
                    table.ForeignKey(
                        name: "FK_guest_sessions_guest_accounts_guest_id",
                        column: x => x.guest_id,
                        principalSchema: "public",
                        principalTable: "guest_accounts",
                        principalColumn: "guest_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_guest_accounts_converted_user",
                schema: "public",
                table: "guest_accounts",
                column: "converted_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_guest_locations_request",
                schema: "public",
                table: "guest_locations",
                columns: new[] { "guest_id", "request_reference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_guest_usage_idempotency",
                schema: "public",
                table: "guest_request_usage",
                columns: new[] { "guest_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_guest_sessions_expiry",
                schema: "public",
                table: "guest_sessions",
                column: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_guest_sessions_guest",
                schema: "public",
                table: "guest_sessions",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ux_guest_sessions_token_hash",
                schema: "public",
                table: "guest_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_provider_identity_owner",
                schema: "public",
                table: "provider_identity_cases",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_provider_identity_reviewer",
                schema: "public",
                table: "provider_identity_cases",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "ix_provider_identity_status",
                schema: "public",
                table: "provider_identity_cases",
                column: "status");

            // These records are accessed through the backend, never through client DB roles.
            foreach (var table in new[] { "guest_accounts", "guest_sessions", "guest_request_usage",
                "guest_locations", "provider_identity_cases" })
                migrationBuilder.Sql(AuthenticationDataSecuritySql.Secure(table));

            migrationBuilder.Sql("""
                CREATE FUNCTION public.guard_provider_identity_owner() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        IF ROW(NEW.application_id, NEW.user_id) IS DISTINCT FROM ROW(OLD.application_id, OLD.user_id) THEN
                            RAISE EXCEPTION 'Provider identity ownership is immutable.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    -- The existing role application history trigger makes its owner/role immutable.
                    IF NOT EXISTS (
                        SELECT 1 FROM public.role_applications a
                        JOIN public.roles r ON r.role_id = a.role_id
                        WHERE a.application_id = NEW.application_id AND a.user_id = NEW.user_id
                            AND r.role_code = 'service_provider' AND r.scope = 'nearfix') THEN
                        RAISE EXCEPTION 'Identity case must belong to its NearFix provider application owner.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER trg_provider_identity_owner BEFORE INSERT OR UPDATE ON public.provider_identity_cases
                    FOR EACH ROW EXECUTE FUNCTION public.guard_provider_identity_owner();

                CREATE FUNCTION public.guard_guest_record_owner() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    IF NEW.guest_id IS DISTINCT FROM OLD.guest_id THEN
                        RAISE EXCEPTION 'Guest record ownership is immutable.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER trg_guest_session_owner BEFORE UPDATE ON public.guest_sessions
                    FOR EACH ROW EXECUTE FUNCTION public.guard_guest_record_owner();
                CREATE TRIGGER trg_guest_usage_owner BEFORE UPDATE ON public.guest_request_usage
                    FOR EACH ROW EXECUTE FUNCTION public.guard_guest_record_owner();
                CREATE TRIGGER trg_guest_location_owner BEFORE UPDATE ON public.guest_locations
                    FOR EACH ROW EXECUTE FUNCTION public.guard_guest_record_owner();

                DO $ownership_function_access$
                DECLARE
                    function_name text;
                    function_oid oid;
                    grantee_name text;
                    client_role record;
                BEGIN
                    FOREACH function_name IN ARRAY ARRAY['guard_provider_identity_owner', 'guard_guest_record_owner'] LOOP
                        function_oid := to_regprocedure(format('public.%I()', function_name));
                        IF NOT EXISTS (SELECT 1 FROM pg_proc WHERE oid = function_oid
                            AND proowner = 'postgres'::regrole AND NOT prosecdef) THEN
                            RAISE EXCEPTION 'Unexpected ownership or security mode on public.%.', function_name;
                        END IF;
                        EXECUTE format('REVOKE ALL PRIVILEGES ON FUNCTION public.%I() FROM PUBLIC', function_name);
                        FOR grantee_name IN
                            SELECT DISTINCT pg_get_userbyid(acl.grantee)
                            FROM pg_proc p
                            CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) acl
                            WHERE p.oid = function_oid AND acl.grantee <> 0 AND acl.grantee <> 'postgres'::regrole
                        LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON FUNCTION public.%I() FROM %I', function_name, grantee_name);
                        END LOOP;
                        FOR client_role IN SELECT oid, rolname FROM pg_roles
                            WHERE rolname IN ('anon', 'authenticated', 'service_role', 'authenticator')
                        LOOP
                            IF EXISTS (SELECT 1 FROM pg_roles reachable
                                WHERE (reachable.oid = client_role.oid
                                    OR pg_has_role(client_role.oid, reachable.oid, 'USAGE')
                                    OR pg_has_role(client_role.oid, reachable.oid, 'SET'))
                                AND has_function_privilege(reachable.oid, function_oid, 'EXECUTE')) THEN
                                RAISE EXCEPTION 'Role % retains execution access to public.%.', client_role.rolname, function_name;
                            END IF;
                        END LOOP;
                        IF NOT has_function_privilege('postgres', function_oid, 'EXECUTE') THEN
                            RAISE EXCEPTION 'Backend lacks execution access to public.%.', function_name;
                        END IF;
                    END LOOP;
                END
                $ownership_function_access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Explicit rollback removes only this migration's schema; it is not a retention policy.
            migrationBuilder.Sql("""
                DROP TRIGGER trg_provider_identity_owner ON public.provider_identity_cases;
                DROP TRIGGER trg_guest_session_owner ON public.guest_sessions;
                DROP TRIGGER trg_guest_usage_owner ON public.guest_request_usage;
                DROP TRIGGER trg_guest_location_owner ON public.guest_locations;
                DROP FUNCTION public.guard_provider_identity_owner();
                DROP FUNCTION public.guard_guest_record_owner();
                """);
            migrationBuilder.DropTable(
                name: "guest_locations",
                schema: "public");

            migrationBuilder.DropTable(
                name: "guest_request_usage",
                schema: "public");

            migrationBuilder.DropTable(
                name: "guest_sessions",
                schema: "public");

            migrationBuilder.DropTable(
                name: "provider_identity_cases",
                schema: "public");

            migrationBuilder.DropTable(
                name: "guest_accounts",
                schema: "public");
        }
    }
}
