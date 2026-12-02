START TRANSACTION;
DO $preflight$
BEGIN
    IF current_user <> 'postgres' OR NOT EXISTS (
        SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
        RAISE EXCEPTION 'Provider Services requires the existing postgres backend owner with BYPASSRLS.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
        WHERE "MigrationId" = '20261127233441_AddCommonBackendWithSecurity') THEN
        RAISE EXCEPTION 'Reconcile and deploy predecessor migrations before Provider Services.';
    END IF;
END $preflight$;

CREATE TABLE nearfix.services (
    service_id uuid NOT NULL,
    category_id uuid NOT NULL,
    name character varying(150) NOT NULL,
    description character varying(2000),
    is_active boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_services PRIMARY KEY (service_id),
    CONSTRAINT ck_services_description CHECK (description IS NULL OR length(description) <= 2000),
    CONSTRAINT ck_services_name CHECK (length(trim(name)) BETWEEN 1 AND 150),
    CONSTRAINT ck_services_timestamps CHECK (updated_at >= created_at),
    CONSTRAINT fk_services_category FOREIGN KEY (category_id) REFERENCES nearfix.service_categories (category_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.provider_services (
    provider_id uuid NOT NULL,
    service_id uuid NOT NULL,
    is_active boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_provider_services PRIMARY KEY (provider_id, service_id),
    CONSTRAINT ck_provider_services_timestamps CHECK (updated_at >= created_at),
    CONSTRAINT fk_provider_services_provider FOREIGN KEY (provider_id) REFERENCES nearfix.providers (provider_id) ON DELETE RESTRICT,
    CONSTRAINT fk_provider_services_service FOREIGN KEY (service_id) REFERENCES nearfix.services (service_id) ON DELETE RESTRICT
);

CREATE INDEX ix_provider_services_provider ON nearfix.provider_services (provider_id, is_active);

CREATE INDEX ix_provider_services_service ON nearfix.provider_services (service_id, is_active);

CREATE INDEX ix_services_category_listing ON nearfix.services (category_id, is_active, name, service_id);

CREATE INDEX ix_services_listing ON nearfix.services (is_active, name, service_id);

DO $access$
DECLARE
    target text;
    object_id oid;
    grantee_name text;
    client_name text;
    reachable record;
    privilege_name text;
BEGIN
    FOREACH target IN ARRAY ARRAY['services', 'provider_services'] LOOP
        object_id := to_regclass(format('nearfix.%I', target));
        EXECUTE format('ALTER TABLE nearfix.%I ENABLE ROW LEVEL SECURITY', target);
        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM PUBLIC', target);
        FOR grantee_name IN
            SELECT DISTINCT r.rolname FROM pg_class c
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid = a.grantee
            WHERE c.oid = object_id AND r.rolname <> 'postgres'
        LOOP
            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM %I', target, grantee_name);
        END LOOP;
        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
            WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
            RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.%', target;
        END IF;
        FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                FOR reachable IN SELECT oid, rolname FROM pg_roles
                    WHERE rolname=client_name OR pg_has_role(client_name, oid, 'USAGE')
                        OR pg_has_role(client_name, oid, 'SET')
                LOOP
                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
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
VALUES ('20261128155037_AddNearFixProviderServices', '10.0.15');

COMMIT;
