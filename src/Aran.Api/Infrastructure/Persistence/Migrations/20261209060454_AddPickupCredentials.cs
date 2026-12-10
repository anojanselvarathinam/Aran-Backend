using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPickupCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PickupCredentials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedToUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    QrHash = table.Column<byte[]>(type: "bytea", nullable: false),
                    OtpHash = table.Column<byte[]>(type: "bytea", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReissueAvailableAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FailedAttempts = table.Column<int>(type: "integer", nullable: false),
                    ConsumedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickupCredentials", x => x.Id);
                    table.CheckConstraint("CK_PickupCredentials_FailedAttempts", "\"FailedAttempts\" BETWEEN 0 AND 5");
                    table.CheckConstraint("CK_PickupCredentials_Hashes", "octet_length(\"QrHash\") = 32 AND octet_length(\"OtpHash\") = 32");
                    table.CheckConstraint("CK_PickupCredentials_Purpose", "\"Purpose\" = 'pickup'");
                    table.ForeignKey(
                        name: "FK_PickupCredentials_DeliveryAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "DeliveryAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickupCredentials_Donations_DonationId",
                        column: x => x.DonationId,
                        principalTable: "Donations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickupCredentials_ReliefDeliveries_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "ReliefDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PickupCredentials_users_IssuedToUserId",
                        column: x => x.IssuedToUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PickupCredentials_AssignmentId",
                table: "PickupCredentials",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_PickupCredentials_DeliveryId_Purpose_ConsumedAtUtc",
                table: "PickupCredentials",
                columns: new[] { "DeliveryId", "Purpose", "ConsumedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PickupCredentials_DonationId",
                table: "PickupCredentials",
                column: "DonationId");

            migrationBuilder.CreateIndex(
                name: "IX_PickupCredentials_IssuedToUserId",
                table: "PickupCredentials",
                column: "IssuedToUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PickupCredentials");
        }
    }
}
