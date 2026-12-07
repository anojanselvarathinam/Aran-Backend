START TRANSACTION;
CREATE TABLE public.emergency_contacts (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    name character varying(100) NOT NULL,
    phone_number character varying(30) NOT NULL,
    normalized_phone_number character varying(30) NOT NULL,
    relationship character varying(60),
    notify_on_sos boolean NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_emergency_contacts" PRIMARY KEY (id),
    CONSTRAINT "FK_emergency_contacts_users_user_id" FOREIGN KEY (user_id) REFERENCES public.users (user_id) ON DELETE CASCADE
);

CREATE TABLE public.sos_requests (
    id uuid NOT NULL,
    client_request_id uuid NOT NULL,
    owner_user_id uuid,
    owner_guest_id uuid,
    canonical_hash character varying(64) NOT NULL,
    reporter_type character varying(24) NOT NULL,
    is_for_self boolean NOT NULL,
    affected_person_name character varying(120),
    emergency_category character varying(80),
    description character varying(2000),
    reporter_phone character varying(30),
    affected_person_phone character varying(30),
    location_description character varying(1000),
    nearby_landmark character varying(300),
    latitude double precision,
    longitude double precision,
    location_accuracy_meters double precision,
    location_captured_at_utc timestamp with time zone,
    affected_people_count integer,
    urgency character varying(30),
    review_status character varying(24) NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    server_received_at_utc timestamp with time zone NOT NULL,
    server_receipt_status character varying(24) NOT NULL,
    personal_sms_status character varying(32) NOT NULL,
    demonstration_receiver_status character varying(32) NOT NULL,
    corrected_by_admin_id uuid,
    location_corrected_at_utc timestamp with time zone,
    corrected_latitude double precision,
    corrected_longitude double precision,
    location_correction_reason character varying(500),
    CONSTRAINT "PK_sos_requests" PRIMARY KEY (id),
    CONSTRAINT sos_accuracy_range CHECK (location_accuracy_meters IS NULL OR location_accuracy_meters BETWEEN 0 AND 100000),
    CONSTRAINT sos_coordinate_pair CHECK ((latitude IS NULL) = (longitude IS NULL)),
    CONSTRAINT sos_coordinate_range CHECK ((latitude IS NULL OR latitude BETWEEN -90 AND 90) AND (longitude IS NULL OR longitude BETWEEN -180 AND 180)),
    CONSTRAINT sos_corrected_coordinate_pair CHECK ((corrected_latitude IS NULL) = (corrected_longitude IS NULL)),
    CONSTRAINT sos_review_status_valid CHECK (review_status IN ('AwaitingReview','UnderReview','Reviewed')),
    CONSTRAINT sos_single_owner CHECK ((owner_user_id IS NULL) <> (owner_guest_id IS NULL)),
    CONSTRAINT "FK_sos_requests_guest_accounts_owner_guest_id" FOREIGN KEY (owner_guest_id) REFERENCES public.guest_accounts (guest_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_sos_requests_users_owner_user_id" FOREIGN KEY (owner_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE TABLE public.sos_alert_recipients (
    id uuid NOT NULL,
    sos_request_id uuid NOT NULL,
    emergency_contact_id uuid,
    display_name character varying(100) NOT NULL,
    phone_number character varying(30) NOT NULL,
    destination_type character varying(24) NOT NULL,
    CONSTRAINT "PK_sos_alert_recipients" PRIMARY KEY (id),
    CONSTRAINT "FK_sos_alert_recipients_emergency_contacts_emergency_contact_id" FOREIGN KEY (emergency_contact_id) REFERENCES public.emergency_contacts (id) ON DELETE SET NULL,
    CONSTRAINT "FK_sos_alert_recipients_sos_requests_sos_request_id" FOREIGN KEY (sos_request_id) REFERENCES public.sos_requests (id) ON DELETE CASCADE
);

CREATE TABLE public.sos_request_history (
    id uuid NOT NULL,
    sos_request_id uuid NOT NULL,
    event_type character varying(32) NOT NULL,
    previous_value character varying(1000),
    new_value character varying(1000),
    changed_by character varying(200) NOT NULL,
    note character varying(1000),
    changed_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_sos_request_history" PRIMARY KEY (id),
    CONSTRAINT "FK_sos_request_history_sos_requests_sos_request_id" FOREIGN KEY (sos_request_id) REFERENCES public.sos_requests (id) ON DELETE CASCADE
);

CREATE INDEX "IX_emergency_contacts_user_id" ON public.emergency_contacts (user_id);

CREATE UNIQUE INDEX "IX_emergency_contacts_user_id_normalized_phone_number" ON public.emergency_contacts (user_id, normalized_phone_number);

CREATE INDEX "IX_sos_alert_recipients_emergency_contact_id" ON public.sos_alert_recipients (emergency_contact_id);

CREATE INDEX "IX_sos_alert_recipients_sos_request_id" ON public.sos_alert_recipients (sos_request_id);

CREATE INDEX "IX_sos_request_history_sos_request_id_changed_at_utc" ON public.sos_request_history (sos_request_id, changed_at_utc);

CREATE UNIQUE INDEX "IX_sos_requests_owner_guest_id_client_request_id" ON public.sos_requests (owner_guest_id, client_request_id) WHERE owner_guest_id IS NOT NULL;

CREATE UNIQUE INDEX "IX_sos_requests_owner_user_id_client_request_id" ON public.sos_requests (owner_user_id, client_request_id) WHERE owner_user_id IS NOT NULL;

CREATE INDEX "IX_sos_requests_review_status_server_received_at_utc" ON public.sos_requests (review_status, server_received_at_utc);

DO $sos_table_security$
DECLARE target text; client_role record;
BEGIN
    FOREACH target IN ARRAY ARRAY['emergency_contacts','sos_requests','sos_request_history','sos_alert_recipients'] LOOP
        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', target);
        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC', target);
        FOR client_role IN SELECT rolname FROM pg_roles
            WHERE rolname IN ('anon','authenticated','service_role','authenticator') LOOP
            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM %I', target, client_role.rolname);
        END LOOP;
    END LOOP;
END
$sos_table_security$;

CREATE FUNCTION public.guard_sos_request_identity() RETURNS trigger
LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF ROW(NEW.owner_user_id, NEW.owner_guest_id, NEW.client_request_id, NEW.canonical_hash)
       IS DISTINCT FROM ROW(OLD.owner_user_id, OLD.owner_guest_id, OLD.client_request_id, OLD.canonical_hash) THEN
        RAISE EXCEPTION 'SOS request identity and owner are immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_sos_request_identity BEFORE UPDATE ON public.sos_requests
    FOR EACH ROW EXECUTE FUNCTION public.guard_sos_request_identity();
REVOKE ALL PRIVILEGES ON FUNCTION public.guard_sos_request_identity() FROM PUBLIC;

CREATE FUNCTION public.reject_sos_history_mutation() RETURNS trigger
LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    RAISE EXCEPTION 'SOS history cannot be modified or deleted.' USING ERRCODE = '23514';
END;
$$;
CREATE TRIGGER trg_sos_history_immutable BEFORE UPDATE OR DELETE ON public.sos_request_history
    FOR EACH ROW EXECUTE FUNCTION public.reject_sos_history_mutation();
REVOKE ALL PRIVILEGES ON FUNCTION public.reject_sos_history_mutation() FROM PUBLIC;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203212203_AddRescueLinkSos', '10.0.15');

COMMIT;

START TRANSACTION;
ALTER TABLE public.sos_requests ADD demonstration_sms_status text NOT NULL DEFAULT '';

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203213132_AddSosCommunicationStatus', '10.0.15');

COMMIT;

START TRANSACTION;
ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint', 'ServiceLabourCharge', 'SosRequest', 'EmergencyContact'));

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203214332_AddSosAuditEntityTypes', '10.0.15');

COMMIT;

