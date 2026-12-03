START TRANSACTION;
DO $preflight$
BEGIN
    IF current_user <> 'postgres' OR NOT EXISTS
        (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
        RAISE EXCEPTION 'NearFix Jobs requires the existing postgres backend owner with BYPASSRLS.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
        WHERE "MigrationId" = '20261128200713_AddNearFixBookings') THEN
        RAISE EXCEPTION 'Deploy prerequisite NearFix Booking migration before Jobs.';
    END IF;
END $preflight$;
LOCK TABLE nearfix.providers, nearfix.bookings IN SHARE ROW EXCLUSIVE MODE;

DROP INDEX nearfix.ux_bookings_one_active_provider;

ALTER TABLE nearfix.bookings ADD CONSTRAINT "AK_bookings_booking_id_provider_id" UNIQUE (booking_id, provider_id);

CREATE TABLE nearfix.jobs (
    job_id uuid NOT NULL,
    booking_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    status character varying(24) NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    started_at_utc timestamp with time zone,
    work_completed_at_utc timestamp with time zone,
    confirmed_at_utc timestamp with time zone,
    CONSTRAINT pk_jobs PRIMARY KEY (job_id),
    CONSTRAINT ck_jobs_lifecycle CHECK ((status = 'Pending' AND started_at_utc IS NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'InProgress' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NULL AND confirmed_at_utc IS NULL) OR (status = 'AwaitingConfirmation' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NULL) OR (status = 'Completed' AND started_at_utc IS NOT NULL AND work_completed_at_utc IS NOT NULL AND confirmed_at_utc IS NOT NULL)),
    CONSTRAINT ck_jobs_status CHECK (status IN ('Pending','InProgress','AwaitingConfirmation','Completed')),
    CONSTRAINT ck_jobs_timestamps CHECK (updated_at_utc >= created_at_utc AND (started_at_utc IS NULL OR started_at_utc >= created_at_utc) AND (work_completed_at_utc IS NULL OR work_completed_at_utc >= started_at_utc) AND (confirmed_at_utc IS NULL OR confirmed_at_utc >= work_completed_at_utc)),
    CONSTRAINT "FK_jobs_bookings_booking_id_provider_id" FOREIGN KEY (booking_id, provider_id) REFERENCES nearfix.bookings (booking_id, provider_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.job_status_history (
    history_id uuid NOT NULL,
    job_id uuid NOT NULL,
    previous_status character varying(24),
    new_status character varying(24) NOT NULL,
    actor_user_id uuid,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT pk_job_status_history PRIMARY KEY (history_id),
    CONSTRAINT ck_job_history_transition CHECK ((previous_status IS NULL AND new_status = 'Pending') OR (previous_status IS NOT NULL AND ((previous_status = 'Pending' AND new_status = 'InProgress') OR (previous_status = 'InProgress' AND new_status = 'AwaitingConfirmation') OR (previous_status = 'AwaitingConfirmation' AND new_status = 'Completed')))),
    CONSTRAINT "FK_job_status_history_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_job_status_history_users_actor_user_id" FOREIGN KEY (actor_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE INDEX "IX_job_status_history_actor_user_id" ON nearfix.job_status_history (actor_user_id);

CREATE INDEX ix_job_status_history_job ON nearfix.job_status_history (job_id, created_at_utc, history_id);

CREATE UNIQUE INDEX ux_job_status_history_transition ON nearfix.job_status_history (job_id, new_status);

CREATE INDEX "IX_jobs_booking_id_provider_id" ON nearfix.jobs (booking_id, provider_id);

CREATE INDEX ix_jobs_provider_history ON nearfix.jobs (provider_id, created_at_utc, job_id);

CREATE UNIQUE INDEX ux_jobs_booking ON nearfix.jobs (booking_id);

CREATE UNIQUE INDEX ux_jobs_one_active_provider ON nearfix.jobs (provider_id) WHERE status IN ('Pending','InProgress','AwaitingConfirmation');

INSERT INTO nearfix.jobs (job_id, booking_id, provider_id, status, created_at_utc, updated_at_utc)
SELECT gen_random_uuid(), booking_id, provider_id, 'Pending', accepted_at_utc, accepted_at_utc
FROM nearfix.bookings WHERE status = 'Accepted';
INSERT INTO nearfix.job_status_history
    (history_id, job_id, previous_status, new_status, actor_user_id, created_at_utc)
SELECT gen_random_uuid(), job_id, NULL, 'Pending', NULL, created_at_utc FROM nearfix.jobs;

CREATE FUNCTION nearfix.reject_job_history_mutation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    RAISE EXCEPTION 'Job status history is append-only.' USING ERRCODE = '42501';
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.reject_job_history_mutation() FROM PUBLIC;
CREATE TRIGGER trg_job_history_append_only
BEFORE UPDATE OR DELETE OR TRUNCATE ON nearfix.job_status_history
FOR EACH STATEMENT EXECUTE FUNCTION nearfix.reject_job_history_mutation();

CREATE FUNCTION nearfix.require_job_history() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM nearfix.job_status_history h
        WHERE h.job_id = NEW.job_id AND h.new_status = NEW.status
          AND h.created_at_utc = NEW.updated_at_utc
          AND h.previous_status IS NOT DISTINCT FROM
            CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD.status END) THEN
        RAISE EXCEPTION 'Every job transition requires matching durable history.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_job_history() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER trg_job_requires_history AFTER INSERT OR UPDATE ON nearfix.jobs
DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION nearfix.require_job_history();

CREATE FUNCTION nearfix.require_accepted_booking_job() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF NEW.status = 'Accepted' AND NOT EXISTS
        (SELECT 1 FROM nearfix.jobs j WHERE j.booking_id = NEW.booking_id) THEN
        RAISE EXCEPTION 'Booking acceptance requires an atomic job reservation.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.require_accepted_booking_job() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER trg_accepted_booking_requires_job AFTER INSERT OR UPDATE ON nearfix.bookings
DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION nearfix.require_accepted_booking_job();

CREATE FUNCTION nearfix.guard_job_lifecycle() RETURNS trigger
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
            OR NOT ((OLD.status = 'Pending' AND NEW.status = 'InProgress')
                OR (OLD.status = 'InProgress' AND NEW.status = 'AwaitingConfirmation')
                OR (OLD.status = 'AwaitingConfirmation' AND NEW.status = 'Completed')) THEN
            RAISE EXCEPTION 'Invalid or repeated job transition.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $body$;
REVOKE ALL PRIVILEGES ON FUNCTION nearfix.guard_job_lifecycle() FROM PUBLIC;
CREATE TRIGGER trg_job_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON nearfix.jobs
FOR EACH ROW EXECUTE FUNCTION nearfix.guard_job_lifecycle();
CREATE TRIGGER trg_job_no_truncate BEFORE TRUNCATE ON nearfix.jobs
FOR EACH STATEMENT EXECUTE FUNCTION nearfix.guard_job_lifecycle();

DO $access$
DECLARE target text; object_id oid; grantee_name text;
    client_name text; reachable record; privilege_name text;
BEGIN
    FOREACH target IN ARRAY ARRAY['jobs', 'job_status_history'] LOOP
        object_id := to_regclass(format('nearfix.%I', target));
        EXECUTE format('ALTER TABLE nearfix.%I ENABLE ROW LEVEL SECURITY', target);
        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM PUBLIC', target);
        FOR grantee_name IN SELECT DISTINCT r.rolname FROM pg_class c
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid=object_id AND r.rolname <> 'postgres' LOOP
            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM %I', target, grantee_name);
        END LOOP;
        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
            WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
            RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.%', target;
        END IF;
        FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                FOR reachable IN SELECT oid FROM pg_roles WHERE rolname=client_name
                    OR pg_has_role(client_name, oid, 'USAGE') OR pg_has_role(client_name, oid, 'SET') LOOP
                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE',
                        'TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
                        IF has_table_privilege(reachable.oid, object_id, privilege_name) THEN
                            RAISE EXCEPTION 'Unexpected client table access on nearfix.%', target;
                        END IF;
                    END LOOP;
                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','REFERENCES'] LOOP
                        IF has_any_column_privilege(reachable.oid, object_id, privilege_name) THEN
                            RAISE EXCEPTION 'Unexpected client column access on nearfix.%', target;
                        END IF;
                    END LOOP;
                END LOOP;
            END IF;
        END LOOP;
    END LOOP;
END $access$;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261129231339_AddNearFixJobs', '10.0.15');

COMMIT;

