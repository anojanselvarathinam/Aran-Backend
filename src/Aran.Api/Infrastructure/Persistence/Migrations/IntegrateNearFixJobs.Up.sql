START TRANSACTION;
ALTER TABLE public.notifications DROP CONSTRAINT ck_notifications_type_module;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_lifecycle;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_status;

ALTER TABLE nearfix.job_status_history DROP CONSTRAINT ck_job_history_transition;

ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

ALTER TABLE nearfix.jobs ADD cancelled_at_utc timestamp with time zone;

ALTER TABLE nearfix.bookings ADD agreed_distance_km numeric(12,3);

ALTER TABLE nearfix.bookings ADD agreed_transport_charge_lkr numeric(12,2);

ALTER TABLE nearfix.bookings ADD agreed_transport_rate_lkr_per_km numeric(12,2);

ALTER TABLE nearfix.bookings ADD arrival_verified boolean NOT NULL DEFAULT FALSE;

ALTER TABLE nearfix.bookings ADD booking_type character varying(16) NOT NULL DEFAULT 'Legacy';

ALTER TABLE nearfix.bookings ADD cancellation_deadline_at_utc timestamp with time zone;

ALTER TABLE nearfix.bookings ADD cancellation_reminder_at_utc timestamp with time zone;

ALTER TABLE nearfix.bookings ADD cancellation_reminder_sent_at_utc timestamp with time zone;

ALTER TABLE nearfix.bookings ADD cancelled_by_user_id uuid;

ALTER TABLE nearfix.bookings ADD transport_charge_eligible boolean NOT NULL DEFAULT FALSE;

ALTER TABLE nearfix.bookings ADD transport_rate_consent_version uuid;

ALTER TABLE nearfix.bookings ALTER COLUMN booking_type DROP DEFAULT;

CREATE TABLE nearfix.start_work_requests (
    request_id uuid NOT NULL,
    job_id uuid NOT NULL,
    status character varying(16) NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    reminder_at_utc timestamp with time zone,
    reminder_sent_at_utc timestamp with time zone,
    expires_at_utc timestamp with time zone,
    resolved_by_user_id uuid,
    reason character varying(1000),
    CONSTRAINT pk_start_work_requests PRIMARY KEY (request_id),
    CONSTRAINT ck_start_work_request_status CHECK (status IN ('Pending','Approved','Rejected','Expired','Cancelled')),
    CONSTRAINT "FK_start_work_requests_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.transport_settings (
    setting_id uuid NOT NULL,
    rate_lkr_per_km numeric(12,2) NOT NULL,
    version uuid NOT NULL,
    updated_by_user_id uuid NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT pk_transport_settings PRIMARY KEY (setting_id),
    CONSTRAINT ck_transport_settings_rate CHECK (rate_lkr_per_km >= 0)
);

CREATE TABLE nearfix.start_work_request_history (
    history_id uuid NOT NULL,
    request_id uuid NOT NULL,
    previous_status character varying(16),
    new_status character varying(16) NOT NULL,
    actor_user_id uuid,
    created_at_utc timestamp with time zone NOT NULL,
    reason character varying(1000),
    CONSTRAINT pk_start_work_request_history PRIMARY KEY (history_id),
    CONSTRAINT ck_start_work_history_status CHECK ((previous_status IS NULL AND new_status = 'Pending') OR (previous_status = 'Pending' AND new_status IN ('Approved','Rejected','Expired','Cancelled'))),
    CONSTRAINT "FK_start_work_request_history_start_work_requests_request_id" FOREIGN KEY (request_id) REFERENCES nearfix.start_work_requests (request_id) ON DELETE RESTRICT
);

CREATE UNIQUE INDEX ux_notifications_nearfix_event ON public.notifications (user_id, notification_type, reference_id) WHERE reference_id IS NOT NULL AND notification_type LIKE 'NearFix%';

ALTER TABLE public.notifications ADD CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder') AND module = 'NearFix'));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_lifecycle CHECK ((status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL AND cancelled_at_utc IS NULL) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_status CHECK (status IN ('Pending','InProgress','AwaitingConfirmation','Completed','Cancelled'));

ALTER TABLE nearfix.job_status_history ADD CONSTRAINT ck_job_history_transition CHECK ((previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status = 'Completed'))));

ALTER TABLE nearfix.bookings ADD CONSTRAINT ck_bookings_transport CHECK ((agreed_transport_rate_lkr_per_km IS NULL OR agreed_transport_rate_lkr_per_km >= 0) AND (agreed_distance_km IS NULL OR agreed_distance_km >= 0) AND (agreed_transport_charge_lkr IS NULL OR agreed_transport_charge_lkr >= 0) AND (NOT transport_charge_eligible OR arrival_verified));

ALTER TABLE nearfix.bookings ADD CONSTRAINT ck_bookings_type CHECK (booking_type IN ('Legacy','Advance','SameDay','Instant'));

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting'));

CREATE INDEX ix_start_work_request_history_request ON nearfix.start_work_request_history (request_id, created_at_utc);

CREATE OR REPLACE FUNCTION nearfix.guard_job_lifecycle() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF TG_OP IN ('DELETE','TRUNCATE') THEN
        RAISE EXCEPTION 'Jobs cannot be deleted or truncated.' USING ERRCODE = '42501';
    END IF;
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 'Pending' OR NOT EXISTS
            (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id
                AND b.provider_id = NEW.provider_id AND b.status = 'Accepted') THEN
            RAISE EXCEPTION 'A new job must reserve an accepted booking.' USING ERRCODE = '23514';
        END IF;
    ELSE
        IF (NEW.job_id, NEW.booking_id, NEW.provider_id, NEW.created_at_utc)
            IS DISTINCT FROM (OLD.job_id, OLD.booking_id, OLD.provider_id, OLD.created_at_utc)
            OR NEW.updated_at_utc < OLD.updated_at_utc
            OR (OLD.started_at_utc IS NOT NULL AND NEW.started_at_utc IS DISTINCT FROM OLD.started_at_utc)
            OR (OLD.work_completed_at_utc IS NOT NULL AND NEW.work_completed_at_utc IS DISTINCT FROM OLD.work_completed_at_utc)
            OR (OLD.confirmed_at_utc IS NOT NULL AND NEW.confirmed_at_utc IS DISTINCT FROM OLD.confirmed_at_utc)
            OR (OLD.cancelled_at_utc IS NOT NULL AND NEW.cancelled_at_utc IS DISTINCT FROM OLD.cancelled_at_utc)
            OR NOT ((OLD.status = 'Pending' AND NEW.status IN ('InProgress','Cancelled'))
                OR (OLD.status = 'InProgress' AND NEW.status = 'AwaitingConfirmation')
                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status = 'Completed')) THEN
            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $body$;

CREATE FUNCTION nearfix.require_integrated_job_state() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF NEW.status = 'Cancelled' AND NOT EXISTS
        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id
            AND b.status = 'Cancelled') THEN
        RAISE EXCEPTION 'Cancelled job requires cancelled booking.' USING ERRCODE = '23514';
    END IF;
    IF NEW.status = 'InProgress' AND NOT EXISTS
        (SELECT 1 FROM nearfix.start_work_requests r WHERE r.job_id = NEW.job_id
            AND r.status = 'Approved') THEN
        RAISE EXCEPTION 'Job start requires customer-approved request.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_integrated_job_state() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER trg_integrated_job_state AFTER UPDATE ON nearfix.jobs
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
    EXECUTE FUNCTION nearfix.require_integrated_job_state();

CREATE FUNCTION nearfix.require_cancelled_booking_job() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF OLD.status = 'Accepted' AND NEW.status = 'Cancelled' AND NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id
            AND j.status = 'Cancelled') THEN
        RAISE EXCEPTION 'Accepted booking cancellation requires cancelled job.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_cancelled_booking_job() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER trg_cancelled_booking_job AFTER UPDATE ON nearfix.bookings
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
    EXECUTE FUNCTION nearfix.require_cancelled_booking_job();

CREATE FUNCTION nearfix.guard_start_work_request() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Start Work requests cannot be deleted.' USING ERRCODE = '42501';
    END IF;
    IF TG_OP = 'INSERT' AND (NEW.status <> 'Pending' OR NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j JOIN nearfix.bookings b
            ON b.booking_id = j.booking_id WHERE j.job_id = NEW.job_id
            AND j.status = 'Pending' AND b.status = 'Accepted')) THEN
        RAISE EXCEPTION 'Start Work request requires a pending accepted job.' USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'UPDATE' AND
        ((NEW.request_id, NEW.job_id, NEW.created_at_utc) IS DISTINCT FROM
            (OLD.request_id, OLD.job_id, OLD.created_at_utc)
        OR (NEW.reminder_at_utc, NEW.expires_at_utc) IS DISTINCT FROM
            (OLD.reminder_at_utc, OLD.expires_at_utc)
        OR NOT ((OLD.status = 'Pending' AND NEW.status IN
            ('Approved','Rejected','Expired','Cancelled'))
            OR (OLD.status = 'Pending' AND NEW.status = 'Pending'
                AND OLD.reminder_sent_at_utc IS NULL
                AND NEW.reminder_sent_at_utc IS NOT NULL
                AND NEW.updated_at_utc = OLD.updated_at_utc))
        OR NEW.updated_at_utc < OLD.updated_at_utc) THEN
        RAISE EXCEPTION 'Invalid Start Work request transition.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.guard_start_work_request() FROM PUBLIC;
CREATE TRIGGER trg_start_work_request_guard BEFORE INSERT OR UPDATE OR DELETE
    ON nearfix.start_work_requests FOR EACH ROW
    EXECUTE FUNCTION nearfix.guard_start_work_request();

CREATE FUNCTION nearfix.require_start_work_history() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF NEW.status = 'Approved' AND NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j JOIN nearfix.bookings b
            ON b.booking_id = j.booking_id WHERE j.job_id = NEW.job_id
            AND j.status = 'InProgress' AND b.status = 'Accepted') THEN
        RAISE EXCEPTION 'Approval requires an officially started accepted job.' USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'INSERT' OR NEW.status IS DISTINCT FROM OLD.status THEN
        IF NOT EXISTS (SELECT 1 FROM nearfix.start_work_request_history h
            WHERE h.request_id = NEW.request_id AND h.new_status = NEW.status
                AND h.created_at_utc = NEW.updated_at_utc
                AND h.previous_status IS NOT DISTINCT FROM
                    CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD.status END) THEN
            RAISE EXCEPTION 'Start Work transition requires durable history.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_start_work_history() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER trg_start_work_requires_history
    AFTER INSERT OR UPDATE ON nearfix.start_work_requests
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
    EXECUTE FUNCTION nearfix.require_start_work_history();

CREATE FUNCTION nearfix.reject_start_work_history_mutation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    RAISE EXCEPTION 'Start Work history is append-only.' USING ERRCODE = '42501';
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_start_work_history_mutation() FROM PUBLIC;
CREATE TRIGGER trg_start_work_history_append_only
    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.start_work_request_history
    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_start_work_history_mutation();

ALTER TABLE nearfix.start_work_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.start_work_request_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.transport_settings ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE nearfix.start_work_requests, nearfix.start_work_request_history,
    nearfix.transport_settings FROM PUBLIC;
DO $access$ DECLARE role_name text; BEGIN
    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
            EXECUTE format('REVOKE ALL ON TABLE nearfix.start_work_requests, nearfix.start_work_request_history, nearfix.transport_settings FROM %I', role_name);
        END IF;
    END LOOP;
END $access$;

CREATE INDEX ix_start_work_requests_history ON nearfix.start_work_requests (job_id, created_at_utc);

CREATE UNIQUE INDEX ux_start_work_requests_active_job ON nearfix.start_work_requests (job_id) WHERE status = 'Pending';

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130032354_IntegrateNearFixJobs', '10.0.15');

COMMIT;

