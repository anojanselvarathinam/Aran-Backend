using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $preflight$
                BEGIN
                    IF current_user <> 'postgres' OR NOT EXISTS
                        (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
                        RAISE EXCEPTION 'NearFix Booking requires the existing postgres backend owner with BYPASSRLS.';
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
                        WHERE "MigrationId" = '20261128190230_AddNearFixProviderAvailability') THEN
                        RAISE EXCEPTION 'Deploy prerequisite NearFix migrations before Booking.';
                    END IF;
                END $preflight$;
                """);
            migrationBuilder.CreateTable(
                name: "bookings",
                schema: "nearfix",
                columns: table => new
                {
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    customer_latitude = table.Column<double>(type: "double precision", nullable: false),
                    customer_longitude = table.Column<double>(type: "double precision", nullable: false),
                    preferred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    accepted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    rejected_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expired_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bookings", x => x.booking_id);
                    table.CheckConstraint("ck_bookings_description", "length(trim(work_description)) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_bookings_latitude", "customer_latitude BETWEEN -90 AND 90");
                    table.CheckConstraint("ck_bookings_lifecycle", "(status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL)");
                    table.CheckConstraint("ck_bookings_longitude", "customer_longitude BETWEEN -180 AND 180");
                    table.CheckConstraint("ck_bookings_status", "status IN ('Pending','Accepted','Rejected','Cancelled','Expired')");
                    table.CheckConstraint("ck_bookings_timestamps", "updated_at_utc >= created_at_utc AND preferred_at_utc > created_at_utc");
                    table.ForeignKey(
                        name: "FK_bookings_providers_provider_id",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_bookings_services_service_id",
                        column: x => x.service_id,
                        principalSchema: "nearfix",
                        principalTable: "services",
                        principalColumn: "service_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_bookings_users_customer_user_id",
                        column: x => x.customer_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "booking_messages",
                schema: "nearfix",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sender_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    is_read = table.Column<bool>(type: "boolean", nullable: false),
                    read_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_messages", x => x.message_id);
                    table.CheckConstraint("ck_booking_messages_content", "length(trim(content)) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_booking_messages_read", "is_read = (read_at_utc IS NOT NULL) AND (read_at_utc IS NULL OR read_at_utc >= created_at_utc)");
                    table.ForeignKey(
                        name: "FK_booking_messages_bookings_booking_id",
                        column: x => x.booking_id,
                        principalSchema: "nearfix",
                        principalTable: "bookings",
                        principalColumn: "booking_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_booking_messages_users_sender_user_id",
                        column: x => x.sender_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "booking_status_history",
                schema: "nearfix",
                columns: table => new
                {
                    history_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    new_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_status_history", x => x.history_id);
                    table.CheckConstraint("ck_booking_status_history_status", "new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired'))");
                    table.ForeignKey(
                        name: "FK_booking_status_history_bookings_booking_id",
                        column: x => x.booking_id,
                        principalSchema: "nearfix",
                        principalTable: "bookings",
                        principalColumn: "booking_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_booking_status_history_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_booking_messages_history",
                schema: "nearfix",
                table: "booking_messages",
                columns: new[] { "booking_id", "created_at_utc", "message_id" });

            migrationBuilder.CreateIndex(
                name: "IX_booking_messages_sender_user_id",
                schema: "nearfix",
                table: "booking_messages",
                column: "sender_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_booking_status_history_actor_user_id",
                schema: "nearfix",
                table: "booking_status_history",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_booking_status_history_booking",
                schema: "nearfix",
                table: "booking_status_history",
                columns: new[] { "booking_id", "created_at_utc", "history_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_customer_history",
                schema: "nearfix",
                table: "bookings",
                columns: new[] { "customer_user_id", "created_at_utc", "booking_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_provider_history",
                schema: "nearfix",
                table: "bookings",
                columns: new[] { "provider_id", "created_at_utc", "booking_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_provider_status",
                schema: "nearfix",
                table: "bookings",
                columns: new[] { "provider_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_bookings_service_id",
                schema: "nearfix",
                table: "bookings",
                column: "service_id");

            migrationBuilder.CreateIndex(
                name: "ux_bookings_one_active_provider",
                schema: "nearfix",
                table: "bookings",
                column: "provider_id",
                unique: true,
                filter: "status = 'Accepted'");

            migrationBuilder.Sql("""
                DO $access$
                DECLARE target text; object_id oid; grantee_name text;
                    client_name text; reachable record; privilege_name text;
                BEGIN
                    FOREACH target IN ARRAY ARRAY['bookings', 'booking_messages', 'booking_status_history'] LOOP
                        object_id := to_regclass(format('nearfix.%I', target));
                        EXECUTE format('ALTER TABLE nearfix.%I ENABLE ROW LEVEL SECURITY', target);
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM PUBLIC', target);
                        FOR grantee_name IN SELECT DISTINCT r.rolname FROM pg_class c
                            CROSS JOIN LATERAL aclexplode(c.relacl) a
                            JOIN pg_roles r ON r.oid=a.grantee
                            WHERE c.oid=object_id AND r.rolname <> 'postgres' LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM %I', target, grantee_name);
                        END LOOP;
                        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
                            WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
                            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
                            RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.%', target;
                        END IF;
                        FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                                FOR reachable IN SELECT oid FROM pg_roles WHERE rolname=client_name
                                    OR pg_has_role(client_name, oid, 'USAGE') OR pg_has_role(client_name, oid, 'SET') LOOP
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE',
                                        'TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
                                        IF has_table_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client table access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','REFERENCES'] LOOP
                                        IF has_any_column_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client column access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                END LOOP;
                            END IF;
                        END LOOP;
                    END LOOP;
                END $access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "booking_messages",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "booking_status_history",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "bookings",
                schema: "nearfix");
        }
    }
}
