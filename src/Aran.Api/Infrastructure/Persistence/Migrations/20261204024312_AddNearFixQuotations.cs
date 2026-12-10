using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixQuotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "quotations",
                schema: "nearfix",
                columns: table => new
                {
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    labour_total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    materials_total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    inspection_total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    travel_total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    customer_total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotations", x => x.quotation_id);
                    table.CheckConstraint("ck_quotations_lifecycle", "(status = 'AwaitingApproval' AND decided_by_user_id IS NULL AND decided_at_utc IS NULL AND rejection_reason IS NULL) OR (status = 'Approved' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND rejection_reason IS NULL) OR (status = 'Rejected' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND length(trim(rejection_reason)) BETWEEN 3 AND 1000)");
                    table.CheckConstraint("ck_quotations_status", "status IN ('AwaitingApproval','Approved','Rejected')");
                    table.CheckConstraint("ck_quotations_totals", "labour_total_lkr >= 0 AND materials_total_lkr >= 0 AND inspection_total_lkr >= 0 AND travel_total_lkr >= 0 AND customer_total_lkr >= 0");
                    table.ForeignKey(
                        name: "fk_quotations_booking",
                        column: x => x.booking_id,
                        principalSchema: "nearfix",
                        principalTable: "bookings",
                        principalColumn: "booking_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_quotations_job",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "quotation_items",
                schema: "nearfix",
                columns: table => new
                {
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    amount_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quotation_items", x => x.item_id);
                    table.CheckConstraint("ck_quotation_items_amount", "amount_lkr > 0 AND amount_lkr <= 9999999999.99");
                    table.CheckConstraint("ck_quotation_items_description", "length(trim(description)) BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_quotation_items_type", "item_type IN ('Labour','Materials','Inspection','Travel')");
                    table.ForeignKey(
                        name: "fk_quotation_items_quotation",
                        column: x => x.quotation_id,
                        principalSchema: "nearfix",
                        principalTable: "quotations",
                        principalColumn: "quotation_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_quotation_items_quotation",
                schema: "nearfix",
                table: "quotation_items",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotations_customer_status",
                schema: "nearfix",
                table: "quotations",
                columns: new[] { "customer_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_quotations_job_id",
                schema: "nearfix",
                table: "quotations",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "ix_quotations_provider_status",
                schema: "nearfix",
                table: "quotations",
                columns: new[] { "provider_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_quotations_booking",
                schema: "nearfix",
                table: "quotations",
                column: "booking_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quotation_items",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "quotations",
                schema: "nearfix");
        }
    }
}
