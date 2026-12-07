using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRescueLinkSos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "emergency_contacts",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    phone_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    normalized_phone_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    relationship = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    notify_on_sos = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_emergency_contacts", x => x.id);
                    table.ForeignKey(
                        name: "FK_emergency_contacts_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sos_requests",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    owner_guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    canonical_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reporter_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    is_for_self = table.Column<bool>(type: "boolean", nullable: false),
                    affected_person_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    emergency_category = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    reporter_phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    affected_person_phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    location_description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    nearby_landmark = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    location_accuracy_meters = table.Column<double>(type: "double precision", nullable: true),
                    location_captured_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    affected_people_count = table.Column<int>(type: "integer", nullable: true),
                    urgency = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    review_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    server_received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    server_receipt_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    personal_sms_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    demonstration_receiver_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    corrected_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    location_corrected_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    corrected_latitude = table.Column<double>(type: "double precision", nullable: true),
                    corrected_longitude = table.Column<double>(type: "double precision", nullable: true),
                    location_correction_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sos_requests", x => x.id);
                    table.CheckConstraint("sos_accuracy_range", "location_accuracy_meters IS NULL OR location_accuracy_meters BETWEEN 0 AND 100000");
                    table.CheckConstraint("sos_coordinate_pair", "(latitude IS NULL) = (longitude IS NULL)");
                    table.CheckConstraint("sos_coordinate_range", "(latitude IS NULL OR latitude BETWEEN -90 AND 90) AND (longitude IS NULL OR longitude BETWEEN -180 AND 180)");
                    table.CheckConstraint("sos_corrected_coordinate_pair", "(corrected_latitude IS NULL) = (corrected_longitude IS NULL)");
                    table.CheckConstraint("sos_review_status_valid", "review_status IN ('AwaitingReview','UnderReview','Reviewed')");
                    table.CheckConstraint("sos_single_owner", "(owner_user_id IS NULL) <> (owner_guest_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_sos_requests_guest_accounts_owner_guest_id",
                        column: x => x.owner_guest_id,
                        principalSchema: "public",
                        principalTable: "guest_accounts",
                        principalColumn: "guest_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_sos_requests_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sos_alert_recipients",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sos_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    emergency_contact_id = table.Column<Guid>(type: "uuid", nullable: true),
                    display_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    phone_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    destination_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sos_alert_recipients", x => x.id);
                    table.ForeignKey(
                        name: "FK_sos_alert_recipients_emergency_contacts_emergency_contact_id",
                        column: x => x.emergency_contact_id,
                        principalSchema: "public",
                        principalTable: "emergency_contacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_sos_alert_recipients_sos_requests_sos_request_id",
                        column: x => x.sos_request_id,
                        principalSchema: "public",
                        principalTable: "sos_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sos_request_history",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sos_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    previous_value = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    new_value = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    changed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sos_request_history", x => x.id);
                    table.ForeignKey(
                        name: "FK_sos_request_history_sos_requests_sos_request_id",
                        column: x => x.sos_request_id,
                        principalSchema: "public",
                        principalTable: "sos_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_emergency_contacts_user_id",
                schema: "public",
                table: "emergency_contacts",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_emergency_contacts_user_id_normalized_phone_number",
                schema: "public",
                table: "emergency_contacts",
                columns: new[] { "user_id", "normalized_phone_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sos_alert_recipients_emergency_contact_id",
                schema: "public",
                table: "sos_alert_recipients",
                column: "emergency_contact_id");

            migrationBuilder.CreateIndex(
                name: "IX_sos_alert_recipients_sos_request_id",
                schema: "public",
                table: "sos_alert_recipients",
                column: "sos_request_id");

            migrationBuilder.CreateIndex(
                name: "IX_sos_request_history_sos_request_id_changed_at_utc",
                schema: "public",
                table: "sos_request_history",
                columns: new[] { "sos_request_id", "changed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_sos_requests_owner_guest_id_client_request_id",
                schema: "public",
                table: "sos_requests",
                columns: new[] { "owner_guest_id", "client_request_id" },
                unique: true,
                filter: "owner_guest_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_sos_requests_owner_user_id_client_request_id",
                schema: "public",
                table: "sos_requests",
                columns: new[] { "owner_user_id", "client_request_id" },
                unique: true,
                filter: "owner_user_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_sos_requests_review_status_server_received_at_utc",
                schema: "public",
                table: "sos_requests",
                columns: new[] { "review_status", "server_received_at_utc" });

            migrationBuilder.Sql("""
                DO $sos_table_security$
                DECLARE target text; client_role record;
                BEGIN
                    FOREACH target IN ARRAY ARRAY['emergency_contacts','sos_requests','sos_request_history','sos_alert_recipients'] LOOP
                        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', target);
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC', target);
                        FOR client_role IN SELECT rolname FROM pg_roles
                            WHERE rolname IN ('anon','authenticated','service_role','authenticator') LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM %I', target, client_role.rolname);
                        END LOOP;
                    END LOOP;
                END
                $sos_table_security$;

                CREATE FUNCTION public.guard_sos_request_identity() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    IF ROW(NEW.owner_user_id, NEW.owner_guest_id, NEW.client_request_id, NEW.canonical_hash)
                       IS DISTINCT FROM ROW(OLD.owner_user_id, OLD.owner_guest_id, OLD.client_request_id, OLD.canonical_hash) THEN
                        RAISE EXCEPTION 'SOS request identity and owner are immutable.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER trg_sos_request_identity BEFORE UPDATE ON public.sos_requests
                    FOR EACH ROW EXECUTE FUNCTION public.guard_sos_request_identity();
                REVOKE ALL PRIVILEGES ON FUNCTION public.guard_sos_request_identity() FROM PUBLIC;

                CREATE FUNCTION public.reject_sos_history_mutation() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    RAISE EXCEPTION 'SOS history cannot be modified or deleted.' USING ERRCODE = '23514';
                END;
                $$;
                CREATE TRIGGER trg_sos_history_immutable BEFORE UPDATE OR DELETE ON public.sos_request_history
                    FOR EACH ROW EXECUTE FUNCTION public.reject_sos_history_mutation();
                REVOKE ALL PRIVILEGES ON FUNCTION public.reject_sos_history_mutation() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_sos_history_immutable ON public.sos_request_history; DROP TRIGGER IF EXISTS trg_sos_request_identity ON public.sos_requests; DROP FUNCTION IF EXISTS public.reject_sos_history_mutation(); DROP FUNCTION IF EXISTS public.guard_sos_request_identity();");
            migrationBuilder.DropTable(
                name: "sos_alert_recipients",
                schema: "public");

            migrationBuilder.DropTable(
                name: "sos_request_history",
                schema: "public");

            migrationBuilder.DropTable(
                name: "emergency_contacts",
                schema: "public");

            migrationBuilder.DropTable(
                name: "sos_requests",
                schema: "public");
        }
    }
}
