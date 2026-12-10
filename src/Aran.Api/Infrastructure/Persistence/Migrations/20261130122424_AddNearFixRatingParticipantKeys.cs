using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixRatingParticipantKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_job_ratings_reviewer_user_id",
                schema: "nearfix",
                table: "job_ratings",
                column: "reviewer_user_id");

            migrationBuilder.AddForeignKey(
                name: "FK_job_ratings_providers_provider_id",
                schema: "nearfix",
                table: "job_ratings",
                column: "provider_id",
                principalSchema: "nearfix",
                principalTable: "providers",
                principalColumn: "provider_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_job_ratings_users_reviewed_user_id",
                schema: "nearfix",
                table: "job_ratings",
                column: "reviewed_user_id",
                principalSchema: "public",
                principalTable: "users",
                principalColumn: "user_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_job_ratings_users_reviewer_user_id",
                schema: "nearfix",
                table: "job_ratings",
                column: "reviewer_user_id",
                principalSchema: "public",
                principalTable: "users",
                principalColumn: "user_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_job_ratings_providers_provider_id",
                schema: "nearfix",
                table: "job_ratings");

            migrationBuilder.DropForeignKey(
                name: "FK_job_ratings_users_reviewed_user_id",
                schema: "nearfix",
                table: "job_ratings");

            migrationBuilder.DropForeignKey(
                name: "FK_job_ratings_users_reviewer_user_id",
                schema: "nearfix",
                table: "job_ratings");

            migrationBuilder.DropIndex(
                name: "IX_job_ratings_reviewer_user_id",
                schema: "nearfix",
                table: "job_ratings");
        }
    }
}
