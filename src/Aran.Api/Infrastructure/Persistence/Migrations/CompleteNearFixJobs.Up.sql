START TRANSACTION;
DROP INDEX nearfix.ux_jobs_one_active_provider;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_lifecycle;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_status;

ALTER TABLE nearfix.job_status_history DROP CONSTRAINT ck_job_history_transition;

CREATE TABLE nearfix.arrival_reports (
    report_id uuid NOT NULL,
    job_id uuid NOT NULL,
    latitude double precision NOT NULL,
    longitude double precision NOT NULL,
    reported_at_utc timestamp with time zone NOT NULL,
    status character varying(16) NOT NULL,
    decided_by_user_id uuid,
    decided_at_utc timestamp with time zone,
    dispute_reason character varying(1000),
    CONSTRAINT "PK_arrival_reports" PRIMARY KEY (report_id),
    CONSTRAINT ck_arrival_report_coordinates CHECK (latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180),
    CONSTRAINT ck_arrival_report_decision CHECK ((status = 'Pending' AND decided_by_user_id IS NULL AND decided_at_utc IS NULL AND dispute_reason IS NULL) OR (status = 'Confirmed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND dispute_reason IS NULL) OR (status = 'Disputed' AND decided_by_user_id IS NOT NULL AND decided_at_utc IS NOT NULL AND length(trim(dispute_reason)) BETWEEN 3 AND 1000)),
    CONSTRAINT "FK_arrival_reports_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.completion_reviews (
    review_id uuid NOT NULL,
    job_id uuid NOT NULL,
    source character varying(24) NOT NULL,
    status character varying(16) NOT NULL,
    customer_reason character varying(1000),
    created_at_utc timestamp with time zone NOT NULL,
    reviewed_by_user_id uuid,
    reviewed_at_utc timestamp with time zone,
    admin_note character varying(2000),
    CONSTRAINT "PK_completion_reviews" PRIMARY KEY (review_id),
    CONSTRAINT ck_completion_review_source CHECK (source IN ('CustomerRejection','NoConfirmation') AND (source <> 'CustomerRejection' OR length(trim(customer_reason)) BETWEEN 3 AND 1000)),
    CONSTRAINT ck_completion_review_status CHECK ((status = 'Open' AND reviewed_by_user_id IS NULL AND reviewed_at_utc IS NULL AND admin_note IS NULL) OR (status = 'Reviewed' AND reviewed_by_user_id IS NOT NULL AND reviewed_at_utc IS NOT NULL AND length(trim(admin_note)) BETWEEN 3 AND 2000)),
    CONSTRAINT "FK_completion_reviews_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE UNIQUE INDEX ux_jobs_one_active_provider ON nearfix.jobs (provider_id) WHERE status IN ('Pending','InProgress','AwaitingConfirmation','Disputed');

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_lifecycle CHECK ((status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status IN ('AwaitingConfirmation','Disputed') AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL AND cancelled_at_utc IS NULL) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_status CHECK (status IN ('Pending','InProgress','AwaitingConfirmation','Disputed','Completed','Cancelled'));

ALTER TABLE nearfix.job_status_history ADD CONSTRAINT ck_job_history_transition CHECK ((previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed')))));

CREATE UNIQUE INDEX "IX_arrival_reports_job_id" ON nearfix.arrival_reports (job_id);

CREATE UNIQUE INDEX "IX_completion_reviews_job_id_source" ON nearfix.completion_reviews (job_id, source);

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
                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status IN ('Completed','Disputed'))) THEN
            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $body$;

ALTER TABLE nearfix.arrival_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.completion_reviews ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE nearfix.arrival_reports, nearfix.completion_reviews FROM PUBLIC;
DO $access$ DECLARE role_name text; BEGIN
    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
            EXECUTE format('REVOKE ALL ON TABLE nearfix.arrival_reports, nearfix.completion_reviews FROM %I', role_name);
        END IF;
    END LOOP;
END $access$;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130044431_CompleteNearFixJobs', '10.0.15');

COMMIT;

