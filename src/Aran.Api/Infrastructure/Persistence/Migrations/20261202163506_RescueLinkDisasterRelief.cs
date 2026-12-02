using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RescueLinkDisasterRelief : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Disasters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TitleEnglish = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TitleSinhala = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TitleTamil = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContentEnglish = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    ContentSinhala = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    ContentTamil = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    Category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SourceAttribution = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    VerificationStatus = table.Column<int>(type: "integer", nullable: false),
                    PublicationStatus = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Disasters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReliefRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AffectedPersonCount = table.Column<int>(type: "integer", nullable: false),
                    Urgency = table.Column<int>(type: "integer", nullable: false),
                    LocationDescription = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Latitude = table.Column<double>(type: "double precision", nullable: true),
                    Longitude = table.Column<double>(type: "double precision", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AdminNotes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReliefRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Shelters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Address = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Latitude = table.Column<double>(type: "double precision", nullable: false),
                    Longitude = table.Column<double>(type: "double precision", nullable: false),
                    ContactName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ContactPhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Capacity = table.Column<int>(type: "integer", nullable: false),
                    AvailablePlaces = table.Column<int>(type: "integer", nullable: false),
                    FacilitiesJson = table.Column<string>(type: "text", nullable: false),
                    SourceAttribution = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsVerified = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shelters", x => x.Id);
                    table.CheckConstraint("CK_Shelter_Capacity", "\"AvailablePlaces\" <= \"Capacity\"");
                });

            migrationBuilder.CreateTable(
                name: "PreparednessGuidance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisasterInformationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TitleEnglish = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TitleSinhala = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TitleTamil = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContentEnglish = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    ContentSinhala = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    ContentTamil = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    Category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SourceAttribution = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    VerificationStatus = table.Column<int>(type: "integer", nullable: false),
                    PublicationStatus = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreparednessGuidance", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PreparednessGuidance_Disasters_DisasterInformationId",
                        column: x => x.DisasterInformationId,
                        principalTable: "Disasters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReliefRequestItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReliefRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ItemName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReliefRequestItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReliefRequestItems_ReliefRequests_ReliefRequestId",
                        column: x => x.ReliefRequestId,
                        principalTable: "ReliefRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReliefRequestStatusHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReliefRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousStatus = table.Column<int>(type: "integer", nullable: true),
                    NewStatus = table.Column<int>(type: "integer", nullable: false),
                    ChangedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReliefRequestStatusHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReliefRequestStatusHistory_ReliefRequests_ReliefRequestId",
                        column: x => x.ReliefRequestId,
                        principalTable: "ReliefRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EvacuationGuidance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShelterId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentEnglish = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    ContentSinhala = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    ContentTamil = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    SourceAttribution = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsVerified = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvacuationGuidance", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvacuationGuidance_Shelters_ShelterId",
                        column: x => x.ShelterId,
                        principalTable: "Shelters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Disasters_PublicationStatus_VerificationStatus_ExpiresAt",
                table: "Disasters",
                columns: new[] { "PublicationStatus", "VerificationStatus", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EvacuationGuidance_ShelterId",
                table: "EvacuationGuidance",
                column: "ShelterId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PreparednessGuidance_DisasterInformationId",
                table: "PreparednessGuidance",
                column: "DisasterInformationId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefRequestItems_ReliefRequestId",
                table: "ReliefRequestItems",
                column: "ReliefRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefRequests_OwnerId_CreatedAt",
                table: "ReliefRequests",
                columns: new[] { "OwnerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefRequests_Status_Urgency_CreatedAt",
                table: "ReliefRequests",
                columns: new[] { "Status", "Urgency", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefRequestStatusHistory_ReliefRequestId_ChangedAt",
                table: "ReliefRequestStatusHistory",
                columns: new[] { "ReliefRequestId", "ChangedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EvacuationGuidance");

            migrationBuilder.DropTable(
                name: "PreparednessGuidance");

            migrationBuilder.DropTable(
                name: "ReliefRequestItems");

            migrationBuilder.DropTable(
                name: "ReliefRequestStatusHistory");

            migrationBuilder.DropTable(
                name: "Shelters");

            migrationBuilder.DropTable(
                name: "Disasters");

            migrationBuilder.DropTable(
                name: "ReliefRequests");
        }
    }
}
