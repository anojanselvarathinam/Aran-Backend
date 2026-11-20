using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixBookingActorMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BookingActorMapping",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Issuer = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Subject = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ParticipantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    IssuerByteLength = table.Column<int>(type: "int", nullable: false, computedColumnSql: "DATALENGTH([Issuer])", stored: true),
                    SubjectByteLength = table.Column<int>(type: "int", nullable: false, computedColumnSql: "DATALENGTH([Subject])", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingActorMapping", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BookingActorMapping_Issuer_Subject_IssuerByteLength_SubjectByteLength",
                table: "BookingActorMapping",
                columns: new[] { "Issuer", "Subject", "IssuerByteLength", "SubjectByteLength" },
                unique: true)
                .Annotation("SqlServer:Clustered", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookingActorMapping");
        }
    }
}
