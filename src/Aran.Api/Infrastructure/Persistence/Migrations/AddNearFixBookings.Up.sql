START TRANSACTION;
DO $preflight$
BEGIN
    IF current_user <> 'postgres' OR NOT EXISTS
        (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
        RAISE EXCEPTION 'NearFix Booking requires the existing postgres backend owner with BYPASSRLS.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
        WHERE "MigrationId" = '20261128190230_AddNearFixProviderAvailability') THEN
        RAISE EXCEPTION 'Deploy prerequisite NearFix migrations before Booking.';
    END IF;
END $preflight$;

CREATE TABLE nearfix.bookings (
    booking_id uuid NOT NULL,
    customer_user_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    service_id uuid NOT NULL,
    work_description character varying(2000) NOT NULL,
    customer_latitude double precision NOT NULL,
    customer_longitude double precision NOT NULL,
    preferred_at_utc timestamp with time zone NOT NULL,
    status character varying(16) NOT NULL,
    reason character varying(1000),
    created_at_utc timestamp with time zone NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    accepted_at_utc timestamp with time zone,
    rejected_at_utc timestamp with time zone,
    cancelled_at_utc timestamp with time zone,
    expired_at_utc timestamp with time zone,
    CONSTRAINT pk_bookings PRIMARY KEY (booking_id),
    CONSTRAINT ck_bookings_description CHECK (length(trim(work_description)) BETWEEN 1 AND 2000),
    CONSTRAINT ck_bookings_latitude CHECK (customer_latitude BETWEEN -90 AND 90),
    CONSTRAINT ck_bookings_lifecycle CHECK ((status = 'Pending' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Accepted' AND accepted_at_utc IS NOT NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Rejected' AND accepted_at_utc IS NULL AND rejected_at_utc IS NOT NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NULL) OR (status = 'Cancelled' AND rejected_at_utc IS NULL AND cancelled_at_utc IS NOT NULL AND expired_at_utc IS NULL) OR (status = 'Expired' AND accepted_at_utc IS NULL AND rejected_at_utc IS NULL AND cancelled_at_utc IS NULL AND expired_at_utc IS NOT NULL)),
    CONSTRAINT ck_bookings_longitude CHECK (customer_longitude BETWEEN -180 AND 180),
    CONSTRAINT ck_bookings_status CHECK (status IN ('Pending','Accepted','Rejected','Cancelled','Expired')),
    CONSTRAINT ck_bookings_timestamps CHECK (updated_at_utc >= created_at_utc AND preferred_at_utc > created_at_utc),
    CONSTRAINT "FK_bookings_providers_provider_id" FOREIGN KEY (provider_id) REFERENCES nearfix.providers (provider_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_bookings_services_service_id" FOREIGN KEY (service_id) REFERENCES nearfix.services (service_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_bookings_users_customer_user_id" FOREIGN KEY (customer_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.booking_messages (
    message_id uuid NOT NULL,
    booking_id uuid NOT NULL,
    sender_user_id uuid NOT NULL,
    content character varying(2000) NOT NULL,
    is_read boolean NOT NULL,
    read_at_utc timestamp with time zone,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT pk_booking_messages PRIMARY KEY (message_id),
    CONSTRAINT ck_booking_messages_content CHECK (length(trim(content)) BETWEEN 1 AND 2000),
    CONSTRAINT ck_booking_messages_read CHECK (is_read = (read_at_utc IS NOT NULL) AND (read_at_utc IS NULL OR read_at_utc >= created_at_utc)),
    CONSTRAINT "FK_booking_messages_bookings_booking_id" FOREIGN KEY (booking_id) REFERENCES nearfix.bookings (booking_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_booking_messages_users_sender_user_id" FOREIGN KEY (sender_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.booking_status_history (
    history_id uuid NOT NULL,
    booking_id uuid NOT NULL,
    previous_status character varying(16),
    new_status character varying(16) NOT NULL,
    actor_user_id uuid,
    reason character varying(1000),
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT pk_booking_status_history PRIMARY KEY (history_id),
    CONSTRAINT ck_booking_status_history_status CHECK (new_status IN ('Pending','Accepted','Rejected','Cancelled','Expired') AND (previous_status IS NULL OR previous_status IN ('Pending','Accepted','Rejected','Cancelled','Expired'))),
    CONSTRAINT "FK_booking_status_history_bookings_booking_id" FOREIGN KEY (booking_id) REFERENCES nearfix.bookings (booking_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_booking_status_history_users_actor_user_id" FOREIGN KEY (actor_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE INDEX ix_booking_messages_history ON nearfix.booking_messages (booking_id, created_at_utc, message_id);

CREATE INDEX "IX_booking_messages_sender_user_id" ON nearfix.booking_messages (sender_user_id);

CREATE INDEX "IX_booking_status_history_actor_user_id" ON nearfix.booking_status_history (actor_user_id);

CREATE INDEX ix_booking_status_history_booking ON nearfix.booking_status_history (booking_id, created_at_utc, history_id);

CREATE INDEX ix_bookings_customer_history ON nearfix.bookings (customer_user_id, created_at_utc, booking_id);

CREATE INDEX ix_bookings_provider_history ON nearfix.bookings (provider_id, created_at_utc, booking_id);

CREATE INDEX ix_bookings_provider_status ON nearfix.bookings (provider_id, status);

CREATE INDEX "IX_bookings_service_id" ON nearfix.bookings (service_id);

CREATE UNIQUE INDEX ux_bookings_one_active_provider ON nearfix.bookings (provider_id) WHERE status = 'Accepted';

DO $access$
DECLARE target text; object_id oid; grantee_name text;
    client_name text; reachable record; privilege_name text;
BEGIN
    FOREACH target IN ARRAY ARRAY['bookings', 'booking_messages', 'booking_status_history'] LOOP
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
VALUES ('20261128200713_AddNearFixBookings', '10.0.15');

COMMIT;
