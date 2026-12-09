using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Task24_GuestReliefOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "OwnerId",
                table: "ReliefRequests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerGuestId",
                table: "ReliefRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReliefRequests_OwnerGuestId_CreatedAt",
                table: "ReliefRequests",
                columns: new[] { "OwnerGuestId", "CreatedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReliefRequests_ExactlyOneOwner",
                table: "ReliefRequests",
                sql: "(\"OwnerId\" IS NOT NULL AND \"OwnerGuestId\" IS NULL) OR (\"OwnerId\" IS NULL AND \"OwnerGuestId\" IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_ReliefRequests_guest_accounts_OwnerGuestId",
                table: "ReliefRequests",
                column: "OwnerGuestId",
                principalSchema: "public",
                principalTable: "guest_accounts",
                principalColumn: "guest_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DO $$ BEGIN IF EXISTS (SELECT 1 FROM \"ReliefRequests\" WHERE \"OwnerGuestId\" IS NOT NULL) " +
                "THEN RAISE EXCEPTION 'Cannot revert guest relief ownership while guest-owned requests exist.'; " +
                "END IF; END $$;");

            migrationBuilder.DropForeignKey(
                name: "FK_ReliefRequests_guest_accounts_OwnerGuestId",
                table: "ReliefRequests");

            migrationBuilder.DropIndex(
                name: "IX_ReliefRequests_OwnerGuestId_CreatedAt",
                table: "ReliefRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReliefRequests_ExactlyOneOwner",
                table: "ReliefRequests");

            migrationBuilder.DropColumn(
                name: "OwnerGuestId",
                table: "ReliefRequests");

            migrationBuilder.AlterColumn<string>(
                name: "OwnerId",
                table: "ReliefRequests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }
    }
}
