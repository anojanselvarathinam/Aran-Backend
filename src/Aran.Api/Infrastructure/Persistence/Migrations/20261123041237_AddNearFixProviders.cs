using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixProviders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "providers",
                schema: "nearfix",
                columns: table => new
                {
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    display_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    experience_years = table.Column<int>(type: "integer", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    verification_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Pending"),
                    is_available = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_providers", x => x.provider_id);
                    table.CheckConstraint("ck_providers_coordinates_together", "(latitude IS NULL) = (longitude IS NULL)");
                    table.CheckConstraint("ck_providers_experience_years_nonnegative", "experience_years >= 0");
                    table.CheckConstraint("ck_providers_latitude_range", "latitude IS NULL OR (latitude >= -90 AND latitude <= 90)");
                    table.CheckConstraint("ck_providers_longitude_range", "longitude IS NULL OR (longitude >= -180 AND longitude <= 180)");
                    table.CheckConstraint("ck_providers_verification_status", "verification_status IN ('Pending', 'Verified', 'Rejected')");
                });

            migrationBuilder.CreateTable(
                name: "provider_categories",
                schema: "nearfix",
                columns: table => new
                {
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_provider_categories", x => new { x.provider_id, x.category_id });
                    table.ForeignKey(
                        name: "fk_provider_categories_providers_provider_id",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_provider_categories_service_categories_category_id",
                        column: x => x.category_id,
                        principalSchema: "nearfix",
                        principalTable: "service_categories",
                        principalColumn: "category_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_provider_categories_category_id",
                schema: "nearfix",
                table: "provider_categories",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ux_providers_user_id",
                schema: "nearfix",
                table: "providers",
                column: "user_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provider_categories",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "providers",
                schema: "nearfix");
        }
    }
}
