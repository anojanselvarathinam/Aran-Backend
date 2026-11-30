START TRANSACTION;
ALTER TABLE public.notifications DROP CONSTRAINT ck_notifications_type_module;

ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

CREATE TABLE nearfix.commission_rate_versions (
    version_id uuid NOT NULL,
    first_rate_percent numeric(5,2) NOT NULL,
    second_rate_percent numeric(5,2) NOT NULL,
    remaining_rate_percent numeric(5,2) NOT NULL,
    effective_at_utc timestamp with time zone NOT NULL,
    updated_by_user_id uuid,
    CONSTRAINT "PK_commission_rate_versions" PRIMARY KEY (version_id),
    CONSTRAINT ck_commission_rates CHECK (first_rate_percent BETWEEN 0 AND 100 AND second_rate_percent BETWEEN 0 AND 100 AND remaining_rate_percent BETWEEN 0 AND 100)
);

INSERT INTO nearfix.commission_rate_versions (version_id, first_rate_percent, second_rate_percent, remaining_rate_percent, effective_at_utc, updated_by_user_id)
VALUES ('e9f16c7e-d781-459b-963a-0aa9287b32ce', 10.0, 15.0, 20.0, TIMESTAMPTZ '1970-01-01T00:00:00Z', '');

CREATE TABLE nearfix.job_financial_amounts (
    job_id uuid NOT NULL,
    labour_lkr numeric(12,2) NOT NULL,
    approved_by_user_id uuid NOT NULL,
    approved_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_job_financial_amounts" PRIMARY KEY (job_id),
    CONSTRAINT ck_job_financial_labour CHECK (labour_lkr > 0 AND labour_lkr <= 9999999999.99),
    CONSTRAINT "FK_job_financial_amounts_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.job_payments (
    payment_id uuid NOT NULL,
    job_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    customer_user_id uuid NOT NULL,
    commission_version_id uuid NOT NULL,
    method character varying(8) NOT NULL,
    status character varying(32) NOT NULL,
    is_simulated boolean NOT NULL,
    labour_lkr numeric(12,2) NOT NULL,
    transport_lkr numeric(12,2) NOT NULL,
    total_lkr numeric(12,2) NOT NULL,
    commission_lkr numeric(12,2) NOT NULL,
    previous_commission_deducted_lkr numeric(12,2) NOT NULL,
    net_card_earnings_lkr numeric(12,2) NOT NULL,
    confirmed_by_user_id uuid,
    created_at_utc timestamp with time zone NOT NULL,
    paid_at_utc timestamp with time zone,
    CONSTRAINT "PK_job_payments" PRIMARY KEY (payment_id),
    CONSTRAINT ck_payment_amounts CHECK (labour_lkr > 0 AND transport_lkr >= 0 AND total_lkr = labour_lkr + transport_lkr AND commission_lkr >= 0 AND previous_commission_deducted_lkr >= 0 AND net_card_earnings_lkr >= 0),
    CONSTRAINT ck_payment_method_status CHECK ((method = 'Cash' AND status IN ('AwaitingCashConfirmation','Paid') AND NOT is_simulated) OR (method = 'Card' AND status IN ('Pending','Failed','Paid') AND is_simulated)),
    CONSTRAINT ck_payment_paid CHECK ((status = 'Paid' AND paid_at_utc IS NOT NULL) OR (status <> 'Paid' AND paid_at_utc IS NULL AND commission_lkr = 0 AND previous_commission_deducted_lkr = 0 AND net_card_earnings_lkr = 0)),
    CONSTRAINT "FK_job_payments_commission_rate_versions_commission_version_id" FOREIGN KEY (commission_version_id) REFERENCES nearfix.commission_rate_versions (version_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_job_payments_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.commission_allocations (
    allocation_id uuid NOT NULL,
    debt_payment_id uuid NOT NULL,
    card_payment_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    amount_lkr numeric(12,2) NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_commission_allocations" PRIMARY KEY (allocation_id),
    CONSTRAINT ck_allocation_positive CHECK (amount_lkr > 0),
    CONSTRAINT "FK_commission_allocations_job_payments_card_payment_id" FOREIGN KEY (card_payment_id) REFERENCES nearfix.job_payments (payment_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_commission_allocations_job_payments_debt_payment_id" FOREIGN KEY (debt_payment_id) REFERENCES nearfix.job_payments (payment_id) ON DELETE RESTRICT
);

ALTER TABLE public.notifications ADD CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded') AND module = 'NearFix'));

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting'));

CREATE UNIQUE INDEX "IX_commission_allocations_card_payment_id_debt_payment_id" ON nearfix.commission_allocations (card_payment_id, debt_payment_id);

CREATE INDEX "IX_commission_allocations_debt_payment_id" ON nearfix.commission_allocations (debt_payment_id);

CREATE INDEX "IX_commission_allocations_provider_id_debt_payment_id" ON nearfix.commission_allocations (provider_id, debt_payment_id);

CREATE INDEX "IX_commission_rate_versions_effective_at_utc_version_id" ON nearfix.commission_rate_versions (effective_at_utc, version_id);

CREATE INDEX "IX_job_payments_commission_version_id" ON nearfix.job_payments (commission_version_id);

CREATE UNIQUE INDEX "IX_job_payments_job_id" ON nearfix.job_payments (job_id);

CREATE INDEX "IX_job_payments_provider_id_created_at_utc_payment_id" ON nearfix.job_payments (provider_id, created_at_utc, payment_id);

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

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130110303_AddNearFixPayments', '10.0.15');

COMMIT;

