START TRANSACTION;
DROP INDEX public.ux_notifications_nearfix_event;

ALTER TABLE public.notifications ADD event_id uuid;

CREATE UNIQUE INDEX ux_notifications_nearfix_event ON public.notifications (user_id, notification_type, reference_id) WHERE reference_id IS NOT NULL AND event_id IS NULL AND notification_type LIKE 'NearFix%';

CREATE UNIQUE INDEX ux_notifications_nearfix_attempt ON public.notifications (user_id, notification_type, event_id) WHERE event_id IS NOT NULL AND notification_type LIKE 'NearFix%';

ALTER TABLE public.notifications DROP CONSTRAINT ck_notifications_type_module;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_lifecycle;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_status;

ALTER TABLE nearfix.jobs DROP CONSTRAINT ck_jobs_timestamps;

DROP INDEX nearfix.ux_job_status_history_transition;

ALTER TABLE nearfix.job_status_history DROP CONSTRAINT ck_job_history_transition;

DROP INDEX nearfix."IX_completion_reviews_job_id_source";

ALTER TABLE nearfix.bookings DROP CONSTRAINT ck_bookings_lifecycle;

ALTER TABLE nearfix.bookings DROP CONSTRAINT ck_bookings_status;

ALTER TABLE nearfix.booking_status_history DROP CONSTRAINT ck_booking_status_history_status;

ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

ALTER TABLE nearfix.jobs ADD admin_verified_at_utc timestamp with time zone;

ALTER TABLE nearfix.jobs ADD admin_verified_by_user_id uuid;

ALTER TABLE nearfix.jobs ADD terminated_at_utc timestamp with time zone;

ALTER TABLE nearfix.jobs ADD terminated_by_user_id uuid;

ALTER TABLE nearfix.bookings ADD terminated_at_utc timestamp with time zone;

CREATE TABLE nearfix.job_issues (
    issue_id uuid NOT NULL,
    job_id uuid NOT NULL,
    category character varying(32) NOT NULL,
    description character varying(2000) NOT NULL,
    reported_by_user_id uuid NOT NULL,
    reported_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_job_issues" PRIMARY KEY (issue_id),
    CONSTRAINT ck_job_issues_category CHECK (category IN ('ProviderLeft','WorkIncomplete','ProviderNotResponding','Other')),
    CONSTRAINT ck_job_issues_description CHECK (length(trim(description)) BETWEEN 3 AND 2000),
    CONSTRAINT "FK_job_issues_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.job_resolutions (
    resolution_id uuid NOT NULL,
    job_id uuid NOT NULL,
    outcome character varying(32) NOT NULL,
    reason character varying(2000) NOT NULL,
    evidence_summary character varying(2000),
    admin_user_id uuid NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_job_resolutions" PRIMARY KEY (resolution_id),
    CONSTRAINT ck_job_resolutions_evidence CHECK ((outcome <> 'VerifiedCompletion' AND (evidence_summary IS NULL OR length(trim(evidence_summary)) BETWEEN 3 AND 2000)) OR (outcome = 'VerifiedCompletion' AND evidence_summary IS NOT NULL AND length(trim(evidence_summary)) BETWEEN 3 AND 2000)),
    CONSTRAINT ck_job_resolutions_outcome CHECK (outcome IN ('ResumeWork','VerifiedCompletion','TerminateIncomplete','ContinueInvestigation')),
    CONSTRAINT ck_job_resolutions_reason CHECK (length(trim(reason)) BETWEEN 3 AND 2000),
    CONSTRAINT "FK_job_resolutions_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

ALTER TABLE public.notifications ADD CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated') AND module = 'NearFix'));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_lifecycle CHECK ((status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Disputed' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NULL AND ((confirmed_at_utc IS NOT NULL AND admin_verified_at_utc IS NULL AND admin_verified_by_user_id IS NULL) OR (confirmed_at_utc IS NULL AND admin_verified_at_utc IS NOT NULL AND admin_verified_by_user_id IS NOT NULL))) OR (status = 'Cancelled' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND terminated_at_utc IS NULL AND admin_verified_at_utc IS NULL) OR (status = 'Terminated' AND started_at_utc IS NOT NULL AND confirmed_at_utc IS NULL AND cancelled_at_utc IS NULL AND terminated_at_utc IS NOT NULL AND terminated_by_user_id IS NOT NULL AND admin_verified_at_utc IS NULL));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_status CHECK (status IN ('Pending','InProgress','AwaitingConfirmation','Disputed','Completed','Cancelled','Terminated'));

ALTER TABLE nearfix.jobs ADD CONSTRAINT ck_jobs_timestamps CHECK (updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc) AND (admin_verified_at_utc IS NULL OR admin_verified_at_utc >= started_at_utc) AND (terminated_at_utc IS NULL OR terminated_at_utc >= started_at_utc));

ALTER TABLE nearfix.job_status_history ADD CONSTRAINT ck_job_history_transition CHECK ((previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status IN ('InProgress','Cancelled')) OR (previous_status = 'InProgress' AND new_status IN ('AwaitingConfirmation','Disputed')) OR (previous_status = 'AwaitingConfirmation' AND new_status IN ('Completed','Disputed','Terminated')) OR (previous_status = 'Disputed' AND new_status IN ('InProgress','Completed','Terminated')))));

CREATE INDEX "IX_completion_reviews_job_id_created_at_utc" ON nearfix.completion_reviews (job_id, created_at_utc);

ALTER TABLE nearfix.bookings ADD CONSTRAINT ck_bookings_lifecycle CHECK ((status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL AND terminated_at_utc IS NULL) OR (status = 'Terminated' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL AND terminated_at_utc IS NOT NULL));

ALTER TABLE nearfix.bookings ADD CONSTRAINT ck_bookings_status CHECK (status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated'));

ALTER TABLE nearfix.booking_status_history ADD CONSTRAINT ck_booking_status_history_status CHECK (new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired','Terminated')));

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution'));

CREATE INDEX "IX_job_issues_job_id_reported_at_utc_issue_id" ON nearfix.job_issues (job_id, reported_at_utc, issue_id);

CREATE INDEX "IX_job_resolutions_job_id_created_at_utc_resolution_id" ON nearfix.job_resolutions (job_id, created_at_utc, resolution_id);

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
            OR NEW.updated_at_utc <= OLD.updated_at_utc
            OR (OLD.started_at_utc IS NOT NULL AND NEW.started_at_utc IS DISTINCT FROM OLD.started_at_utc)
            OR (OLD.confirmed_at_utc IS NOT NULL AND NEW.confirmed_at_utc IS DISTINCT FROM OLD.confirmed_at_utc)
            OR (OLD.cancelled_at_utc IS NOT NULL AND NEW.cancelled_at_utc IS DISTINCT FROM OLD.cancelled_at_utc)
            OR (OLD.terminated_at_utc IS NOT NULL AND NEW.terminated_at_utc IS DISTINCT FROM OLD.terminated_at_utc)
            OR (OLD.admin_verified_at_utc IS NOT NULL AND NEW.admin_verified_at_utc IS DISTINCT FROM OLD.admin_verified_at_utc)
            OR (NOT (OLD.status = 'Disputed' AND NEW.status = 'InProgress')
                AND OLD.work_completed_at_utc IS NOT NULL
                AND NEW.work_completed_at_utc IS DISTINCT FROM OLD.work_completed_at_utc)
            OR NOT ((OLD.status = 'Pending' AND NEW.status IN ('InProgress','Cancelled'))
                OR (OLD.status = 'InProgress' AND NEW.status IN ('AwaitingConfirmation','Disputed'))
                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status IN ('Completed','Disputed','Terminated'))
                OR (OLD.status = 'Disputed' AND NEW.status IN ('InProgress','Completed','Terminated'))) THEN
            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $body$;

CREATE OR REPLACE FUNCTION nearfix.require_integrated_job_state() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF NEW.status = 'Cancelled' AND NOT EXISTS
        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id AND b.status = 'Cancelled') THEN
        RAISE EXCEPTION 'Cancelled job requires cancelled booking.' USING ERRCODE = '23514';
    END IF;
    IF NEW.status = 'Terminated' AND NOT EXISTS
        (SELECT 1 FROM nearfix.bookings b WHERE b.booking_id = NEW.booking_id AND b.status = 'Terminated') THEN
        RAISE EXCEPTION 'Terminated job requires terminated booking.' USING ERRCODE = '23514';
    END IF;
    IF NEW.status = 'InProgress' AND NOT EXISTS
        (SELECT 1 FROM nearfix.start_work_requests r WHERE r.job_id = NEW.job_id AND r.status = 'Approved') THEN
        RAISE EXCEPTION 'Job start requires customer-approved request.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;

CREATE OR REPLACE FUNCTION nearfix.require_cancelled_booking_job() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF OLD.status = 'Accepted' AND NEW.status = 'Cancelled' AND NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id AND j.status = 'Cancelled') THEN
        RAISE EXCEPTION 'Accepted booking cancellation requires cancelled job.' USING ERRCODE = '23514';
    END IF;
    IF OLD.status = 'Accepted' AND NEW.status = 'Terminated' AND NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id AND j.status = 'Terminated') THEN
        RAISE EXCEPTION 'Accepted booking termination requires terminated job.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;

ALTER TABLE nearfix.job_issues ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.job_resolutions ENABLE ROW LEVEL SECURITY;
CREATE FUNCTION nearfix.reject_job_case_mutation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    RAISE EXCEPTION 'Job issue and resolution records are append-only.' USING ERRCODE = '42501';
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_job_case_mutation() FROM PUBLIC;
CREATE TRIGGER trg_job_issues_append_only
    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_issues
    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_job_case_mutation();
CREATE TRIGGER trg_job_resolutions_append_only
    BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_resolutions
    FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_job_case_mutation();
REVOKE ALL ON TABLE nearfix.job_issues, nearfix.job_resolutions FROM PUBLIC;
DO $access$ DECLARE role_name text; BEGIN
    FOREACH role_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
            EXECUTE format('REVOKE ALL ON TABLE nearfix.job_issues, nearfix.job_resolutions FROM %I', role_name);
        END IF;
    END LOOP;
END $access$;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130065054_ResolveNearFixDisputes', '10.0.15');

COMMIT;

