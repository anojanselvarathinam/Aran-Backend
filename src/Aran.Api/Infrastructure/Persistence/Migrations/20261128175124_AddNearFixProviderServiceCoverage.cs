using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixProviderServiceCoverage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "service_radius_km",
                schema: "nearfix",
                table: "providers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_providers_service_radius_km",
                schema: "nearfix",
                table: "providers",
                sql: "service_radius_km IS NULL OR service_radius_km BETWEEN 1 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_providers_service_radius_km",
                schema: "nearfix",
                table: "providers");

            migrationBuilder.DropColumn(
                name: "service_radius_km",
                schema: "nearfix",
                table: "providers");
        }
    }
}
