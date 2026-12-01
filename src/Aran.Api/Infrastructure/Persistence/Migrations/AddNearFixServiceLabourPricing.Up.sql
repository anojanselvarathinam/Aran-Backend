START TRANSACTION;
ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

ALTER TABLE nearfix.services ADD fixed_labour_charge_lkr numeric(12,2);

ALTER TABLE nearfix.services ADD labour_price_version_id uuid;

ALTER TABLE nearfix.job_financial_amounts ADD labour_price_version_id uuid;

ALTER TABLE nearfix.bookings ADD agreed_labour_charge_lkr numeric(12,2);

ALTER TABLE nearfix.bookings ADD labour_price_version_id uuid;

CREATE TABLE nearfix.service_labour_charge_versions (
    version_id uuid NOT NULL,
    service_id uuid NOT NULL,
    amount_lkr numeric(12,2) NOT NULL,
    changed_by_admin_user_id uuid NOT NULL,
    effective_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT pk_service_labour_charge_versions PRIMARY KEY (version_id),
    CONSTRAINT ck_service_labour_charge_versions_amount CHECK (amount_lkr > 0 AND amount_lkr <= 9999999999.99),
    CONSTRAINT fk_service_labour_charge_versions_service FOREIGN KEY (service_id) REFERENCES nearfix.services (service_id) ON DELETE RESTRICT
);

ALTER TABLE nearfix.services ADD CONSTRAINT ck_services_fixed_labour_charge CHECK ((fixed_labour_charge_lkr IS NULL AND labour_price_version_id IS NULL) OR (fixed_labour_charge_lkr > 0 AND fixed_labour_charge_lkr <= 9999999999.99 AND labour_price_version_id IS NOT NULL));

CREATE INDEX "IX_job_financial_amounts_labour_price_version_id" ON nearfix.job_financial_amounts (labour_price_version_id);

CREATE INDEX "IX_bookings_labour_price_version_id" ON nearfix.bookings (labour_price_version_id);

ALTER TABLE nearfix.bookings ADD CONSTRAINT ck_bookings_labour_snapshot CHECK ((agreed_labour_charge_lkr IS NULL AND labour_price_version_id IS NULL) OR (agreed_labour_charge_lkr > 0 AND agreed_labour_charge_lkr <= 9999999999.99 AND labour_price_version_id IS NOT NULL));

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge'));

CREATE INDEX ix_service_labour_charge_versions_history ON nearfix.service_labour_charge_versions (service_id, effective_at_utc DESC, version_id DESC);

ALTER TABLE nearfix.bookings ADD CONSTRAINT fk_bookings_labour_price_version FOREIGN KEY (labour_price_version_id) REFERENCES nearfix.service_labour_charge_versions (version_id) ON DELETE RESTRICT;

ALTER TABLE nearfix.job_financial_amounts ADD CONSTRAINT fk_job_financial_amounts_labour_price_version FOREIGN KEY (labour_price_version_id) REFERENCES nearfix.service_labour_charge_versions (version_id) ON DELETE RESTRICT;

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

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130175147_AddNearFixServiceLabourPricing', '10.0.15');

COMMIT;

