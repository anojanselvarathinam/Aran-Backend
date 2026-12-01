using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixServiceLabourPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.AddColumn<decimal>(
                name: "fixed_labour_charge_lkr",
                schema: "nearfix",
                table: "services",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "services",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "job_financial_amounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "agreed_labour_charge_lkr",
                schema: "nearfix",
                table: "bookings",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "service_labour_charge_versions",
                schema: "nearfix",
                columns: table => new
                {
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    changed_by_admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_labour_charge_versions", x => x.version_id);
                    table.CheckConstraint("ck_service_labour_charge_versions_amount", "amount_lkr > 0 AND amount_lkr <= 9999999999.99");
                    table.ForeignKey(
                        name: "fk_service_labour_charge_versions_service",
                        column: x => x.service_id,
                        principalSchema: "nearfix",
                        principalTable: "services",
                        principalColumn: "service_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_services_fixed_labour_charge",
                schema: "nearfix",
                table: "services",
                sql: "(fixed_labour_charge_lkr IS NULL AND labour_price_version_id IS NULL) OR (fixed_labour_charge_lkr > 0 AND fixed_labour_charge_lkr <= 9999999999.99 AND labour_price_version_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_job_financial_amounts_labour_price_version_id",
                schema: "nearfix",
                table: "job_financial_amounts",
                column: "labour_price_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_labour_price_version_id",
                schema: "nearfix",
                table: "bookings",
                column: "labour_price_version_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_labour_snapshot",
                schema: "nearfix",
                table: "bookings",
                sql: "(agreed_labour_charge_lkr IS NULL AND labour_price_version_id IS NULL) OR (agreed_labour_charge_lkr > 0 AND agreed_labour_charge_lkr <= 9999999999.99 AND labour_price_version_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge')");

            migrationBuilder.CreateIndex(
                name: "ix_service_labour_charge_versions_history",
                schema: "nearfix",
                table: "service_labour_charge_versions",
                columns: new[] { "service_id", "effective_at_utc", "version_id" },
                descending: new[] { false, true, true });

            migrationBuilder.AddForeignKey(
                name: "fk_bookings_labour_price_version",
                schema: "nearfix",
                table: "bookings",
                column: "labour_price_version_id",
                principalSchema: "nearfix",
                principalTable: "service_labour_charge_versions",
                principalColumn: "version_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_job_financial_amounts_labour_price_version",
                schema: "nearfix",
                table: "job_financial_amounts",
                column: "labour_price_version_id",
                principalSchema: "nearfix",
                principalTable: "service_labour_charge_versions",
                principalColumn: "version_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                ALTER TABLE nearfix.service_labour_charge_versions ENABLE ROW LEVEL SECURITY;
                REVOKE ALL PRIVILEGES ON nearfix.service_labour_charge_versions FROM PUBLIC;
                CREATE FUNCTION nearfix.reject_labour_price_history_mutation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    RAISE EXCEPTION 'Service labour price history is append-only.' USING ERRCODE = '42501';
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_labour_price_history_mutation() FROM PUBLIC;
                CREATE TRIGGER trg_labour_price_version_immutable
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.service_labour_charge_versions
                    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_labour_price_history_mutation();
                CREATE FUNCTION nearfix.guard_current_labour_price() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF NEW.fixed_labour_charge_lkr IS NULL AND NEW.labour_price_version_id IS NULL THEN
                        RETURN NEW;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM nearfix.service_labour_charge_versions v
                        WHERE v.version_id = NEW.labour_price_version_id AND v.service_id = NEW.service_id
                            AND v.amount_lkr = NEW.fixed_labour_charge_lkr) THEN
                        RAISE EXCEPTION 'Current service labour price must reference its matching immutable version.'
                            USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $body$;
                REVOKE ALL PRIVILEGES ON FUNCTION nearfix.guard_current_labour_price() FROM PUBLIC;
                CREATE TRIGGER trg_service_current_labour_price
                    BEFORE INSERT OR UPDATE OF fixed_labour_charge_lkr, labour_price_version_id
                    ON nearfix.services FOR EACH ROW EXECUTE FUNCTION nearfix.guard_current_labour_price();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $guard$ BEGIN
                    IF EXISTS (SELECT 1 FROM nearfix.service_labour_charge_versions)
                        OR EXISTS (SELECT 1 FROM nearfix.bookings WHERE labour_price_version_id IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM nearfix.job_financial_amounts WHERE labour_price_version_id IS NOT NULL) THEN
                        RAISE EXCEPTION 'Refusing to remove service labour prices or their historical snapshots.';
                    END IF;
                END $guard$;
                DROP TRIGGER trg_service_current_labour_price ON nearfix.services;
                DROP FUNCTION nearfix.guard_current_labour_price();
                DROP TRIGGER trg_labour_price_version_immutable ON nearfix.service_labour_charge_versions;
                DROP FUNCTION nearfix.reject_labour_price_history_mutation();
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_bookings_labour_price_version",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropForeignKey(
                name: "fk_job_financial_amounts_labour_price_version",
                schema: "nearfix",
                table: "job_financial_amounts");

            migrationBuilder.DropTable(
                name: "service_labour_charge_versions",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_services_fixed_labour_charge",
                schema: "nearfix",
                table: "services");

            migrationBuilder.DropIndex(
                name: "IX_job_financial_amounts_labour_price_version_id",
                schema: "nearfix",
                table: "job_financial_amounts");

            migrationBuilder.DropIndex(
                name: "IX_bookings_labour_price_version_id",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_labour_snapshot",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "fixed_labour_charge_lkr",
                schema: "nearfix",
                table: "services");

            migrationBuilder.DropColumn(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "services");

            migrationBuilder.DropColumn(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "job_financial_amounts");

            migrationBuilder.DropColumn(
                name: "agreed_labour_charge_lkr",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "labour_price_version_id",
                schema: "nearfix",
                table: "bookings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint')");
        }
    }
}
