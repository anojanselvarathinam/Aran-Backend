START TRANSACTION;
DO $preflight$
BEGIN
    IF current_user <> 'postgres' OR NOT EXISTS
        (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
        RAISE EXCEPTION 'Provider Availability requires the existing postgres backend owner with BYPASSRLS.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
        WHERE "MigrationId" = '20261128175124_AddNearFixProviderServiceCoverage') THEN
        RAISE EXCEPTION 'Deploy prerequisite NearFix migrations before Provider Availability.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
        WHERE n.nspname='nearfix' AND c.relname='providers' AND c.relkind='r') THEN
        RAISE EXCEPTION 'Existing nearfix.providers table is required.';
    END IF;
END $preflight$;

ALTER TABLE nearfix.providers ADD deactivation_reason character varying(32);

ALTER TABLE nearfix.providers ADD inactivity_cycle_id uuid;

ALTER TABLE nearfix.providers ADD offline_since_utc timestamp with time zone;

CREATE TABLE nearfix.provider_inactivity_reminders (
    reminder_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    cycle_id uuid NOT NULL,
    offline_since_utc timestamp with time zone NOT NULL,
    status character varying(16) NOT NULL,
    attempt_count integer NOT NULL,
    next_attempt_at_utc timestamp with time zone,
    submitted_at_utc timestamp with time zone,
    confirmed_at_utc timestamp with time zone,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_provider_inactivity_reminders" PRIMARY KEY (reminder_id),
    CONSTRAINT ck_provider_reminder_attempts CHECK (attempt_count BETWEEN 0 AND 3),
    CONSTRAINT ck_provider_reminder_confirmation CHECK (confirmed_at_utc IS NULL OR (submitted_at_utc IS NOT NULL AND confirmed_at_utc >= submitted_at_utc)),
    CONSTRAINT ck_provider_reminder_status CHECK (status IN ('Pending','Sending','Submitted','Failed','Uncertain')),
    CONSTRAINT ck_provider_reminder_submission CHECK ((status = 'Submitted') = (submitted_at_utc IS NOT NULL) AND (submitted_at_utc IS NULL OR submitted_at_utc >= created_at_utc)),
    CONSTRAINT "FK_provider_inactivity_reminders_providers_provider_id" FOREIGN KEY (provider_id) REFERENCES nearfix.providers (provider_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.provider_reactivation_requests (
    request_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    cycle_id uuid NOT NULL,
    status character varying(16) NOT NULL,
    requested_at_utc timestamp with time zone NOT NULL,
    reviewed_by uuid,
    reviewed_at_utc timestamp with time zone,
    review_notes character varying(1000),
    CONSTRAINT "PK_provider_reactivation_requests" PRIMARY KEY (request_id),
    CONSTRAINT ck_provider_reactivation_review CHECK ((status = 'Pending' AND reviewed_at_utc IS NULL AND reviewed_by IS NULL) OR (status <> 'Pending' AND reviewed_at_utc IS NOT NULL AND reviewed_by IS NOT NULL AND reviewed_at_utc >= requested_at_utc)),
    CONSTRAINT ck_provider_reactivation_status CHECK (status IN ('Pending','Approved','Rejected')),
    CONSTRAINT "FK_provider_reactivation_requests_providers_provider_id" FOREIGN KEY (provider_id) REFERENCES nearfix.providers (provider_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.provider_reminder_attempts (
    attempt_id uuid NOT NULL,
    reminder_id uuid NOT NULL,
    number integer NOT NULL,
    status character varying(16) NOT NULL,
    started_at_utc timestamp with time zone NOT NULL,
    completed_at_utc timestamp with time zone,
    CONSTRAINT "PK_provider_reminder_attempts" PRIMARY KEY (attempt_id),
    CONSTRAINT ck_provider_attempt_completion CHECK ((status = 'Started') = (completed_at_utc IS NULL) AND (completed_at_utc IS NULL OR completed_at_utc >= started_at_utc)),
    CONSTRAINT ck_provider_attempt_number CHECK (number BETWEEN 1 AND 3),
    CONSTRAINT ck_provider_attempt_status CHECK (status IN ('Started','Submitted','Failed','Uncertain')),
    CONSTRAINT "FK_provider_reminder_attempts_provider_inactivity_reminders_re~" FOREIGN KEY (reminder_id) REFERENCES nearfix.provider_inactivity_reminders (reminder_id) ON DELETE RESTRICT
);

ALTER TABLE nearfix.providers ADD CONSTRAINT ck_providers_deactivation_reason CHECK (deactivation_reason IS NULL OR (NOT is_active AND deactivation_reason IN ('Inactivity', 'Administrative')));

ALTER TABLE nearfix.providers ADD CONSTRAINT ck_providers_offline_cycle CHECK ((offline_since_utc IS NULL) = (inactivity_cycle_id IS NULL) AND (NOT is_available OR offline_since_utc IS NULL));

CREATE UNIQUE INDEX "IX_provider_inactivity_reminders_provider_id_cycle_id" ON nearfix.provider_inactivity_reminders (provider_id, cycle_id);

CREATE UNIQUE INDEX "IX_provider_reactivation_requests_provider_id" ON nearfix.provider_reactivation_requests (provider_id) WHERE status = 'Pending';

CREATE UNIQUE INDEX "IX_provider_reminder_attempts_reminder_id_number" ON nearfix.provider_reminder_attempts (reminder_id, number);

DO $access$
DECLARE target text; object_id oid; grantee_name text;
    client_name text; reachable record; privilege_name text;
BEGIN
    FOREACH target IN ARRAY ARRAY['provider_inactivity_reminders',
        'provider_reminder_attempts', 'provider_reactivation_requests'] LOOP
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
VALUES ('20261128190230_AddNearFixProviderAvailability', '10.0.15');

COMMIT;
