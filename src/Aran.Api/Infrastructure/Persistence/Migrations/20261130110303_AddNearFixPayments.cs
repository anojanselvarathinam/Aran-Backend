using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.CreateTable(
                name: "commission_rate_versions",
                schema: "nearfix",
                columns: table => new
                {
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    first_rate_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    second_rate_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    remaining_rate_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    effective_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commission_rate_versions", x => x.version_id);
                    table.CheckConstraint("ck_commission_rates", "CAST(first_rate_percent AS numeric) BETWEEN 0 AND 100 AND CAST(second_rate_percent AS numeric) BETWEEN 0 AND 100 AND CAST(remaining_rate_percent AS numeric) BETWEEN 0 AND 100");
                });

            // InsertData renders DBNull.Value as an empty literal for this nullable uuid.
            // Use an explicit SQL NULL while preserving the historical seed values.
            migrationBuilder.Sql("""
                INSERT INTO nearfix.commission_rate_versions
                    (version_id, first_rate_percent, second_rate_percent, remaining_rate_percent,
                     effective_at_utc, updated_by_user_id)
                VALUES ('e9f16c7e-d781-459b-963a-0aa9287b32ce', 10.0, 15.0, 20.0,
                        TIMESTAMPTZ '1970-01-01T00:00:00Z', NULL);
                """);

            migrationBuilder.CreateTable(
                name: "job_financial_amounts",
                schema: "nearfix",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    labour_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_financial_amounts", x => x.job_id);
                    table.CheckConstraint("ck_job_financial_labour", "CAST(labour_lkr AS numeric) > 0 AND labour_lkr <= 9999999999.99");
                    table.ForeignKey(
                        name: "FK_job_financial_amounts_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_payments",
                schema: "nearfix",
                columns: table => new
                {
                    payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commission_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    method = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    is_simulated = table.Column<bool>(type: "boolean", nullable: false),
                    labour_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    transport_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    total_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    commission_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    previous_commission_deducted_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    net_card_earnings_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    paid_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_payments", x => x.payment_id);
                    table.CheckConstraint("ck_payment_amounts", "CAST(labour_lkr AS numeric) > 0 AND CAST(transport_lkr AS numeric) >= 0 AND total_lkr = labour_lkr + transport_lkr AND CAST(commission_lkr AS numeric) >= 0 AND CAST(previous_commission_deducted_lkr AS numeric) >= 0 AND CAST(net_card_earnings_lkr AS numeric) >= 0");
                    table.CheckConstraint("ck_payment_method_status", "(method = 'Cash' AND status IN ('AwaitingCashConfirmation','Paid') AND NOT is_simulated) OR (method = 'Card' AND status IN ('Pending','Failed','Paid') AND is_simulated)");
                    table.CheckConstraint("ck_payment_paid", "(status = 'Paid' AND paid_at_utc IS NOT NULL) OR (status <> 'Paid' AND paid_at_utc IS NULL AND CAST(commission_lkr AS numeric) = 0 AND CAST(previous_commission_deducted_lkr AS numeric) = 0 AND CAST(net_card_earnings_lkr AS numeric) = 0)");
                    table.ForeignKey(
                        name: "FK_job_payments_commission_rate_versions_commission_version_id",
                        column: x => x.commission_version_id,
                        principalSchema: "nearfix",
                        principalTable: "commission_rate_versions",
                        principalColumn: "version_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_job_payments_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "nearfix",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commission_allocations",
                schema: "nearfix",
                columns: table => new
                {
                    allocation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    debt_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    card_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount_lkr = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commission_allocations", x => x.allocation_id);
                    table.CheckConstraint("ck_allocation_positive", "amount_lkr > 0");
                    table.ForeignKey(
                        name: "FK_commission_allocations_job_payments_card_payment_id",
                        column: x => x.card_payment_id,
                        principalSchema: "nearfix",
                        principalTable: "job_payments",
                        principalColumn: "payment_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_commission_allocations_job_payments_debt_payment_id",
                        column: x => x.debt_payment_id,
                        principalSchema: "nearfix",
                        principalTable: "job_payments",
                        principalColumn: "payment_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting')");

            migrationBuilder.CreateIndex(
                name: "IX_commission_allocations_card_payment_id_debt_payment_id",
                schema: "nearfix",
                table: "commission_allocations",
                columns: new[] { "card_payment_id", "debt_payment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_commission_allocations_debt_payment_id",
                schema: "nearfix",
                table: "commission_allocations",
                column: "debt_payment_id");

            migrationBuilder.CreateIndex(
                name: "IX_commission_allocations_provider_id_debt_payment_id",
                schema: "nearfix",
                table: "commission_allocations",
                columns: new[] { "provider_id", "debt_payment_id" });

            migrationBuilder.CreateIndex(
                name: "IX_commission_rate_versions_effective_at_utc_version_id",
                schema: "nearfix",
                table: "commission_rate_versions",
                columns: new[] { "effective_at_utc", "version_id" });

            migrationBuilder.CreateIndex(
                name: "IX_job_payments_commission_version_id",
                schema: "nearfix",
                table: "job_payments",
                column: "commission_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_job_payments_job_id",
                schema: "nearfix",
                table: "job_payments",
                column: "job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_job_payments_provider_id_created_at_utc_payment_id",
                schema: "nearfix",
                table: "job_payments",
                columns: new[] { "provider_id", "created_at_utc", "payment_id" });

            migrationBuilder.Sql("""
                ALTER TABLE nearfix.job_financial_amounts ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.commission_rate_versions ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.job_payments ENABLE ROW LEVEL SECURITY;
                ALTER TABLE nearfix.commission_allocations ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON nearfix.job_financial_amounts, nearfix.commission_rate_versions,
                    nearfix.job_payments, nearfix.commission_allocations FROM PUBLIC;
                CREATE FUNCTION nearfix.reject_financial_history_mutation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    RAISE EXCEPTION 'Financial history cannot be modified or deleted.' USING ERRCODE = '42501';
                END $body$;
                CREATE TRIGGER trg_financial_amount_immutable BEFORE UPDATE OR DELETE ON nearfix.job_financial_amounts
                    FOR EACH ROW EXECUTE FUNCTION nearfix.reject_financial_history_mutation();
                CREATE TRIGGER trg_rate_immutable BEFORE UPDATE OR DELETE ON nearfix.commission_rate_versions
                    FOR EACH ROW EXECUTE FUNCTION nearfix.reject_financial_history_mutation();
                CREATE TRIGGER trg_allocation_immutable BEFORE UPDATE OR DELETE ON nearfix.commission_allocations
                    FOR EACH ROW EXECUTE FUNCTION nearfix.reject_financial_history_mutation();
                CREATE FUNCTION nearfix.guard_payment_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP = 'DELETE' OR OLD.method <> 'Cash' OR OLD.status <> 'AwaitingCashConfirmation'
                        OR NEW.status <> 'Paid' OR NEW.method <> OLD.method
                        OR (NEW.payment_id, NEW.job_id, NEW.provider_id, NEW.customer_user_id,
                            NEW.commission_version_id, NEW.is_simulated, NEW.labour_lkr,
                            NEW.transport_lkr, NEW.total_lkr, NEW.created_at_utc)
                           IS DISTINCT FROM
                           (OLD.payment_id, OLD.job_id, OLD.provider_id, OLD.customer_user_id,
                            OLD.commission_version_id, OLD.is_simulated, OLD.labour_lkr,
                            OLD.transport_lkr, OLD.total_lkr, OLD.created_at_utc) THEN
                        RAISE EXCEPTION 'Invalid payment mutation.' USING ERRCODE = '42501';
                    END IF;
                    RETURN NEW;
                END $body$;
                CREATE TRIGGER trg_payment_guard BEFORE UPDATE OR DELETE ON nearfix.job_payments
                    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_payment_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $guard$ BEGIN RAISE EXCEPTION 'Financial history is append-only; rollback requires separate review.'; END $guard$;");
            migrationBuilder.Sql("""
                DROP TRIGGER trg_payment_guard ON nearfix.job_payments;
                DROP TRIGGER trg_allocation_immutable ON nearfix.commission_allocations;
                DROP TRIGGER trg_rate_immutable ON nearfix.commission_rate_versions;
                DROP TRIGGER trg_financial_amount_immutable ON nearfix.job_financial_amounts;
                DROP FUNCTION nearfix.guard_payment_update();
                DROP FUNCTION nearfix.reject_financial_history_mutation();
                """);
            migrationBuilder.DropTable(
                name: "commission_allocations",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "job_financial_amounts",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "job_payments",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "commission_rate_versions",
                schema: "nearfix");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notifications_type_module",
                schema: "public",
                table: "notifications",
                sql: "(notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated') AND module = 'NearFix')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_logs_entity_type",
                schema: "public",
                table: "audit_logs",
                sql: "entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution')");
        }
    }
}
