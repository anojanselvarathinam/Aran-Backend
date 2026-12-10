using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnableNearFixPaymentRetries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_job_payments_job_id",
                schema: "nearfix",
                table: "job_payments");

            migrationBuilder.CreateIndex(
                name: "IX_job_payments_job_id",
                schema: "nearfix",
                table: "job_payments",
                column: "job_id",
                unique: true,
                filter: "status <> 'Failed'");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION nearfix.guard_payment_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Payment history cannot be deleted.' USING ERRCODE = '42501';
                    END IF;
                    IF (NEW.payment_id, NEW.job_id, NEW.provider_id, NEW.customer_user_id,
                        NEW.commission_version_id, NEW.method, NEW.is_simulated, NEW.labour_lkr,
                        NEW.transport_lkr, NEW.total_lkr, NEW.created_at_utc)
                       IS DISTINCT FROM
                       (OLD.payment_id, OLD.job_id, OLD.provider_id, OLD.customer_user_id,
                        OLD.commission_version_id, OLD.method, OLD.is_simulated, OLD.labour_lkr,
                        OLD.transport_lkr, OLD.total_lkr, OLD.created_at_utc)
                       OR NOT (
                           (OLD.method = 'Cash' AND OLD.status = 'AwaitingCashConfirmation'
                               AND NEW.status = 'Paid')
                           OR (OLD.method = 'Card' AND OLD.is_simulated AND OLD.status = 'Pending'
                               AND NEW.status IN ('Failed', 'Paid'))
                       ) THEN
                        RAISE EXCEPTION 'Invalid payment mutation.' USING ERRCODE = '42501';
                    END IF;
                    RETURN NEW;
                END $body$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $guard$ BEGIN RAISE EXCEPTION 'Payment attempts may exist; rollback requires separate history review.'; END $guard$;");
        }
    }
}
