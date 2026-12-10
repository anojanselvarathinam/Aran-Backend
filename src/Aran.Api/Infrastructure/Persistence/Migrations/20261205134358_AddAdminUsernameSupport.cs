using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminUsernameSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "normalized_username",
                schema: "public",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "username",
                schema: "public",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "users_normalized_username_key",
                schema: "public",
                table: "users",
                column: "normalized_username",
                unique: true,
                filter: "normalized_username IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "users_valid_username",
                schema: "public",
                table: "users",
                sql: "(username IS NULL AND normalized_username IS NULL) OR (username IS NOT NULL AND normalized_username IS NOT NULL AND length(username) BETWEEN 3 AND 32 AND username ~ '^[A-Za-z0-9._-]+$' AND normalized_username = lower(username))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "users_normalized_username_key",
                schema: "public",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "users_valid_username",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "normalized_username",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "username",
                schema: "public",
                table: "users");
        }
    }
}
