using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialNearFixServiceCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "nearfix");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:nearfix.nearfix_service_category_name_ci", "und-u-ks-level2,und-u-ks-level2,icu,False");

            // Npgsql 10 cannot schema-qualify a column collation via UseCollation.
            // Explicit SQL binds the column to this migration-owned collation,
            // independent of the connection's search_path.
            migrationBuilder.Sql("""
                CREATE TABLE nearfix.service_categories (
                    category_id uuid NOT NULL,
                    name character varying(150) COLLATE nearfix.nearfix_service_category_name_ci NOT NULL,
                    description text NULL,
                    is_active boolean NOT NULL,
                    created_at timestamp with time zone NOT NULL,
                    updated_at timestamp with time zone NOT NULL,
                    CONSTRAINT "PK_service_categories" PRIMARY KEY (category_id)
                );
                """);

            migrationBuilder.CreateIndex(
                name: "ux_service_categories_name",
                schema: "nearfix",
                table: "service_categories",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_categories",
                schema: "nearfix");

            // Up creates this collation without IF NOT EXISTS; an existing
            // collation is never silently adopted. RESTRICT protects other users.
            migrationBuilder.Sql("DROP COLLATION nearfix.nearfix_service_category_name_ci RESTRICT;");
        }
    }
}
