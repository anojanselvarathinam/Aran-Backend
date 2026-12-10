using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVolunteerTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ReliefDeliveries_RouteType",
                table: "ReliefDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PickupCredentials_Purpose",
                table: "PickupCredentials");

            migrationBuilder.AddColumn<DateTime>(
                name: "DestinationArrivedAtUtc",
                table: "ReliefDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PickupArrivedAtUtc",
                table: "ReliefDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReliefRequestId",
                table: "Donations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VolunteerPresence",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsOnline = table.Column<bool>(type: "boolean", nullable: false),
                    Latitude = table.Column<double>(type: "double precision", nullable: true),
                    Longitude = table.Column<double>(type: "double precision", nullable: true),
                    OnlineSinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VolunteerPresence", x => x.UserId);
                    table.CheckConstraint("CK_VolunteerPresence_CoordinatesTogether", "(\"Latitude\" IS NULL) = (\"Longitude\" IS NULL)");
                    table.CheckConstraint("CK_VolunteerPresence_Latitude", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("CK_VolunteerPresence_Longitude", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
                    table.ForeignKey(
                        name: "FK_VolunteerPresence_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReliefDeliveries_RouteType",
                table: "ReliefDeliveries",
                sql: "\"RouteType\" BETWEEN 0 AND 4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PickupCredentials_Purpose",
                table: "PickupCredentials",
                sql: "\"Purpose\" IN ('pickup', 'delivery')");

            migrationBuilder.CreateIndex(
                name: "IX_Donations_ReliefRequestId",
                table: "Donations",
                column: "ReliefRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_VolunteerPresence_IsOnline",
                table: "VolunteerPresence",
                column: "IsOnline");

            migrationBuilder.AddForeignKey(
                name: "FK_Donations_ReliefRequests_ReliefRequestId",
                table: "Donations",
                column: "ReliefRequestId",
                principalTable: "ReliefRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Same hardening as the other RescueLink tables: RLS on, no client (anon/authenticated) privileges.
            migrationBuilder.Sql("""
                DO $$
                DECLARE grantee_name text;
                BEGIN
                    ALTER TABLE public."VolunteerPresence" ENABLE ROW LEVEL SECURITY;
                    REVOKE ALL PRIVILEGES ON TABLE public."VolunteerPresence" FROM PUBLIC;
                    FOR grantee_name IN
                        SELECT DISTINCT pg_get_userbyid(acl.grantee)
                        FROM pg_class c
                        CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) acl
                        WHERE c.oid = 'public."VolunteerPresence"'::regclass AND acl.grantee <> 0
                            AND acl.grantee <> c.relowner
                    LOOP
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public."VolunteerPresence" FROM %I', grantee_name);
                    END LOOP;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Donations_ReliefRequests_ReliefRequestId",
                table: "Donations");

            migrationBuilder.DropTable(
                name: "VolunteerPresence");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReliefDeliveries_RouteType",
                table: "ReliefDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PickupCredentials_Purpose",
                table: "PickupCredentials");

            migrationBuilder.DropIndex(
                name: "IX_Donations_ReliefRequestId",
                table: "Donations");

            migrationBuilder.DropColumn(
                name: "DestinationArrivedAtUtc",
                table: "ReliefDeliveries");

            migrationBuilder.DropColumn(
                name: "PickupArrivedAtUtc",
                table: "ReliefDeliveries");

            migrationBuilder.DropColumn(
                name: "ReliefRequestId",
                table: "Donations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReliefDeliveries_RouteType",
                table: "ReliefDeliveries",
                sql: "\"RouteType\" BETWEEN 0 AND 3");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PickupCredentials_Purpose",
                table: "PickupCredentials",
                sql: "\"Purpose\" = 'pickup'");
        }
    }
}
