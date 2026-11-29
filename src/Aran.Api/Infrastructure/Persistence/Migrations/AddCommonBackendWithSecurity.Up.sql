START TRANSACTION;
DO $common_backend_preconditions$
BEGIN
    IF current_user <> 'postgres' OR NOT EXISTS (
        SELECT 1 FROM pg_roles
        WHERE rolname = current_user AND (rolsuper OR rolbypassrls)) THEN
        RAISE EXCEPTION 'Common Backend deployment requires the existing postgres administration role with RLS bypass.';
    END IF;

    IF to_regclass('public."__EFMigrationsHistory"') IS NULL THEN
        RAISE EXCEPTION 'Common Backend requires the existing EF migration history table.';
    END IF;

    IF EXISTS (
        SELECT required.id
        FROM (VALUES
            ('20261121214713_InitialNearFixServiceCategories'),
            ('20261123041237_AddNearFixProviders')) AS required(id)
        EXCEPT SELECT "MigrationId" FROM public."__EFMigrationsHistory") THEN
        RAISE EXCEPTION 'Common Backend requires the two recorded NearFix predecessors.';
    END IF;

    IF EXISTS (
        SELECT 1 FROM (VALUES ('public.users'), ('public.roles'), ('public.user_roles')) AS required(table_name)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_class c
            WHERE c.oid = to_regclass(required.table_name)
              AND c.relkind = 'r'
              AND pg_get_userbyid(c.relowner) = 'postgres'
              AND c.relrowsecurity AND NOT c.relforcerowsecurity)) THEN
        RAISE EXCEPTION 'Common Backend requires postgres-owned, RLS-protected Authentication tables.';
    END IF;

    IF EXISTS (
        SELECT 1 FROM (VALUES
            ('public.users', 'user_id', 'uuid'),
            ('public.users', 'normalized_login_identifier', 'text'),
            ('public.users', 'account_status', 'text'),
            ('public.roles', 'role_id', 'uuid'),
            ('public.roles', 'role_code', 'text'),
            ('public.roles', 'scope', 'text'),
            ('public.user_roles', 'user_id', 'uuid'),
            ('public.user_roles', 'role_id', 'uuid'),
            ('public.user_roles', 'assigned_at', 'timestamp with time zone'))
            AS required(table_name, column_name, type_name)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_attribute a
            WHERE a.attrelid = to_regclass(required.table_name)
              AND a.attname = required.column_name
              AND a.atttypid = required.type_name::regtype
              AND a.attnotnull AND NOT a.attisdropped)) THEN
        RAISE EXCEPTION 'Common Backend Authentication columns, types, or nullability do not match.';
    END IF;

    IF EXISTS (
        SELECT 1 FROM (VALUES
            ('public.users', 'user_id'),
            ('public.roles', 'role_id')) AS required(table_name, column_name)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_constraint k JOIN pg_attribute a
              ON a.attrelid = k.conrelid AND a.attname = required.column_name
            WHERE k.conrelid = to_regclass(required.table_name)
              AND k.contype = 'p' AND k.convalidated
              AND k.conkey = ARRAY[a.attnum]::smallint[]))
        OR NOT EXISTS (
            SELECT 1 FROM pg_constraint k
            WHERE k.conrelid = 'public.user_roles'::regclass
              AND k.contype = 'p' AND k.convalidated
              AND k.conkey = ARRAY[
                  (SELECT attnum FROM pg_attribute WHERE attrelid = k.conrelid AND attname = 'user_id'),
                  (SELECT attnum FROM pg_attribute WHERE attrelid = k.conrelid AND attname = 'role_id')
              ]::smallint[]) THEN
        RAISE EXCEPTION 'Common Backend requires the Authentication primary keys.';
    END IF;

    IF EXISTS (
        SELECT 1 FROM (VALUES
            ('public.users', 'normalized_login_identifier'),
            ('public.roles', 'role_code')) AS required(table_name, column_name)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_index i JOIN pg_attribute a
              ON a.attrelid = i.indrelid AND a.attname = required.column_name
            WHERE i.indrelid = to_regclass(required.table_name)
              AND i.indisunique AND i.indisvalid AND i.indisready AND i.indislive
              AND i.indnkeyatts = 1 AND i.indnatts = 1
              AND i.indkey[0] = a.attnum
              AND i.indexprs IS NULL AND i.indpred IS NULL)) THEN
        RAISE EXCEPTION 'Common Backend requires the Authentication uniqueness guarantees.';
    END IF;

    IF EXISTS (
        SELECT 1 FROM (VALUES
            ('user_id', 'public.users', 'user_id', 'c'),
            ('role_id', 'public.roles', 'role_id', 'r'))
            AS required(column_name, principal_table, principal_column, delete_action)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_constraint k
            JOIN pg_attribute source_column ON source_column.attrelid = k.conrelid
                AND source_column.attname = required.column_name
            JOIN pg_attribute principal_column ON principal_column.attrelid = k.confrelid
                AND principal_column.attname = required.principal_column
            WHERE k.conrelid = 'public.user_roles'::regclass
              AND k.contype = 'f' AND k.convalidated
              AND k.confrelid = to_regclass(required.principal_table)
              AND k.conkey = ARRAY[source_column.attnum]::smallint[]
              AND k.confkey = ARRAY[principal_column.attnum]::smallint[]
              AND k.confdeltype::text = required.delete_action)) THEN
        RAISE EXCEPTION 'Common Backend requires the Authentication role-assignment foreign keys.';
    END IF;

    IF NOT (has_schema_privilege(current_user, 'public', 'USAGE')
        AND has_table_privilege(current_user, 'public.users', 'SELECT')
        AND has_table_privilege(current_user, 'public.users', 'REFERENCES')
        AND has_table_privilege(current_user, 'public.roles', 'SELECT')
        AND has_table_privilege(current_user, 'public.roles', 'REFERENCES')
        AND has_table_privilege(current_user, 'public.user_roles', 'SELECT')
        AND has_table_privilege(current_user, 'public.user_roles', 'INSERT')) THEN
        RAISE EXCEPTION 'Common Backend requires backend access to Authentication users, roles, and assignments.';
    END IF;
END;
$common_backend_preconditions$;

CREATE TABLE public.audit_logs (
    audit_id uuid NOT NULL,
    actor_user_id uuid,
    module character varying(32) NOT NULL,
    action character varying(32) NOT NULL,
    entity_type character varying(64) NOT NULL,
    entity_id uuid,
    old_values jsonb,
    new_values jsonb,
    created_at timestamp with time zone NOT NULL DEFAULT (CURRENT_TIMESTAMP),
    CONSTRAINT pk_audit_logs PRIMARY KEY (audit_id),
    CONSTRAINT ck_audit_logs_action CHECK (action IN ('Created', 'Updated', 'Deleted', 'StatusChanged', 'RoleAssigned', 'RoleRemoved')),
    CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory')),
    CONSTRAINT ck_audit_logs_module CHECK (module IN ('Shared', 'NearFix', 'RescueLink'))
);

CREATE TABLE public.notifications (
    notification_id uuid NOT NULL,
    user_id uuid NOT NULL,
    module character varying(32) NOT NULL,
    title character varying(150) NOT NULL,
    message character varying(500) NOT NULL,
    notification_type character varying(64) NOT NULL,
    reference_id uuid,
    is_read boolean NOT NULL DEFAULT FALSE,
    read_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL DEFAULT (CURRENT_TIMESTAMP),
    CONSTRAINT pk_notifications PRIMARY KEY (notification_id),
    CONSTRAINT ck_notifications_message_non_empty CHECK (btrim(message) <> ''),
    CONSTRAINT ck_notifications_read_state CHECK ((is_read = TRUE AND read_at IS NOT NULL) OR (is_read = FALSE AND read_at IS NULL)),
    CONSTRAINT ck_notifications_title_non_empty CHECK (btrim(title) <> ''),
    CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink')),
    CONSTRAINT fk_notifications_users_user_id FOREIGN KEY (user_id) REFERENCES public.users (user_id) ON DELETE CASCADE
);

CREATE TABLE public.role_applications (
    application_id uuid NOT NULL,
    user_id uuid NOT NULL,
    role_id uuid NOT NULL,
    reason character varying(1000) NOT NULL,
    status character varying(16) NOT NULL DEFAULT 'Pending',
    reviewed_by uuid,
    review_notes character varying(1000),
    reviewed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL DEFAULT (CURRENT_TIMESTAMP),
    updated_at timestamp with time zone NOT NULL DEFAULT (CURRENT_TIMESTAMP),
    CONSTRAINT pk_role_applications PRIMARY KEY (application_id),
    CONSTRAINT ck_role_applications_notes CHECK (review_notes IS NULL OR (length(trim(review_notes)) > 0 AND length(review_notes) <= 1000)),
    CONSTRAINT ck_role_applications_reason CHECK (length(trim(reason)) > 0 AND length(reason) <= 1000),
    CONSTRAINT ck_role_applications_review CHECK ((status IN ('Pending', 'Withdrawn') AND reviewed_by IS NULL AND reviewed_at IS NULL AND review_notes IS NULL) OR (status IN ('Approved', 'Rejected') AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND (status <> 'Rejected' OR review_notes IS NOT NULL))),
    CONSTRAINT ck_role_applications_reviewer CHECK (reviewed_by IS NULL OR reviewed_by <> user_id),
    CONSTRAINT ck_role_applications_status CHECK (status IN ('Pending', 'Approved', 'Rejected', 'Withdrawn')),
    CONSTRAINT ck_role_applications_timestamps CHECK (updated_at >= created_at AND (reviewed_at IS NULL OR (reviewed_at >= created_at AND reviewed_at <= updated_at))),
    CONSTRAINT fk_role_applications_roles_role_id FOREIGN KEY (role_id) REFERENCES public.roles (role_id) ON DELETE RESTRICT,
    CONSTRAINT fk_role_applications_users_reviewed_by FOREIGN KEY (reviewed_by) REFERENCES public.users (user_id) ON DELETE RESTRICT,
    CONSTRAINT fk_role_applications_users_user_id FOREIGN KEY (user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE INDEX ix_audit_logs_actor_history ON public.audit_logs (actor_user_id, created_at, audit_id);

CREATE INDEX ix_audit_logs_entity_history ON public.audit_logs (entity_type, entity_id, created_at, audit_id);

CREATE INDEX ix_audit_logs_history ON public.audit_logs (created_at DESC, audit_id DESC);

CREATE INDEX ix_audit_logs_module_history ON public.audit_logs (module, created_at, audit_id);

CREATE INDEX ix_notifications_user_history ON public.notifications (user_id, created_at DESC, notification_id DESC);

CREATE INDEX ix_notifications_user_unread_history ON public.notifications (user_id, is_read, created_at DESC, notification_id DESC);

CREATE INDEX ix_role_applications_reviewed_by ON public.role_applications (reviewed_by);

CREATE INDEX ix_role_applications_role_id ON public.role_applications (role_id);

CREATE INDEX ix_role_applications_status_history ON public.role_applications (status, created_at DESC, application_id DESC);

CREATE INDEX ix_role_applications_user_history ON public.role_applications (user_id, created_at DESC, application_id DESC);

CREATE UNIQUE INDEX ux_role_applications_pending ON public.role_applications (user_id, role_id) WHERE status = 'Pending';

CREATE FUNCTION public.common_backend_reject_audit_mutation()
RETURNS trigger
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog, pg_temp
AS $audit_guard$
BEGIN
    RAISE EXCEPTION 'Audit history is append-only.' USING ERRCODE = '42501';
END;
$audit_guard$;

CREATE TRIGGER trg_audit_logs_append_only
BEFORE UPDATE OR DELETE OR TRUNCATE ON public.audit_logs
FOR EACH STATEMENT EXECUTE FUNCTION public.common_backend_reject_audit_mutation();

CREATE FUNCTION public.common_backend_guard_notification_read_state()
RETURNS trigger
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog, pg_temp
AS $notification_guard$
BEGIN
    IF OLD.is_read AND (NEW.is_read IS DISTINCT FROM TRUE
        OR NEW.read_at IS DISTINCT FROM OLD.read_at) THEN
        RAISE EXCEPTION 'A read notification must retain its original read timestamp.' USING ERRCODE = '23514';
    END IF;

    -- The existing read-state CHECK validates unread-to-read updates.
    -- Identical updates remain valid; recipient authorization stays in the service.
    RETURN NEW;
END;
$notification_guard$;

CREATE TRIGGER trg_notifications_read_state
BEFORE UPDATE ON public.notifications
FOR EACH ROW EXECUTE FUNCTION public.common_backend_guard_notification_read_state();

CREATE FUNCTION public.common_backend_guard_role_application()
RETURNS trigger
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog, pg_temp
AS $application_guard$
BEGIN
    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
        RAISE EXCEPTION 'Role application history cannot be removed.' USING ERRCODE = '42501';
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.status IS DISTINCT FROM 'Pending' THEN
            RAISE EXCEPTION 'New role applications must be pending.' USING ERRCODE = '23514';
        END IF;
        RETURN NEW;
    END IF;

    IF ROW(NEW.application_id, NEW.user_id, NEW.role_id, NEW.reason, NEW.created_at)
        IS DISTINCT FROM
        ROW(OLD.application_id, OLD.user_id, OLD.role_id, OLD.reason, OLD.created_at) THEN
        RAISE EXCEPTION 'Role application identity and original submission are immutable.' USING ERRCODE = '23514';
    END IF;

    IF OLD.status <> 'Pending' OR NEW.status IS NULL
        OR NEW.status NOT IN ('Withdrawn', 'Approved', 'Rejected') THEN
        RAISE EXCEPTION 'Only a pending role application may transition to a terminal status.' USING ERRCODE = '23514';
    END IF;

    IF NEW.updated_at < OLD.updated_at THEN
        RAISE EXCEPTION 'Role application update time cannot move backwards.' USING ERRCODE = '23514';
    END IF;

    -- Existing CHECK constraints validate review fields and timestamps.
    -- Actor authorization and atomic assignment remain the service's responsibility.
    RETURN NEW;
END;
$application_guard$;

CREATE TRIGGER trg_role_applications_history
BEFORE INSERT OR UPDATE OR DELETE ON public.role_applications
FOR EACH ROW EXECUTE FUNCTION public.common_backend_guard_role_application();

CREATE TRIGGER trg_role_applications_no_truncate
BEFORE TRUNCATE ON public.role_applications
FOR EACH STATEMENT EXECUTE FUNCTION public.common_backend_guard_role_application();

DO $common_backend_access$
DECLARE
    table_name text;
    table_oid oid;
    grantee_name text;
    client_role record;
    function_name text;
    function_oid oid;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['audit_logs', 'notifications', 'role_applications'] LOOP
        table_oid := to_regclass(format('public.%I', table_name));

        -- Do not silently adopt ownership/policies introduced by external DDL hooks.
        IF NOT EXISTS (SELECT 1 FROM pg_class
            WHERE oid = table_oid AND relowner = 'postgres'::regrole
                AND relkind = 'r' AND NOT relforcerowsecurity)
            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = table_oid) THEN
            RAISE EXCEPTION 'Unexpected ownership, FORCE RLS, or policies on public.%; review deployment hooks.', table_name;
        END IF;

        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC', table_name);

        -- Strip all non-backend explicit/default ACL entries, including MAINTAIN.
        -- Only these newly created tables are affected; shared defaults are unchanged.
        FOR grantee_name IN
            SELECT DISTINCT pg_get_userbyid(acl.grantee)
            FROM pg_class c
            CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) acl
            WHERE c.oid = table_oid AND acl.grantee <> 0
                AND acl.grantee <> 'postgres'::regrole
        LOOP
            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM %I', table_name, grantee_name);
        END LOOP;

        -- Fail closed if inherited, SET ROLE, or column grants retain client access.
        -- Revoking membership/shared privileges would affect other modules: do not do it.
        FOR client_role IN SELECT oid, rolname FROM pg_roles
            WHERE rolname IN ('anon', 'authenticated', 'service_role', 'authenticator')
        LOOP
            IF EXISTS (
                SELECT 1 FROM pg_roles reachable
                WHERE (pg_has_role(client_role.oid, reachable.oid, 'USAGE')
                    OR pg_has_role(client_role.oid, reachable.oid, 'SET'))
                AND (has_table_privilege(reachable.oid, table_oid,
                    'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN')
                    OR has_any_column_privilege(reachable.oid, table_oid,
                        'SELECT, INSERT, UPDATE, REFERENCES'))) THEN
                RAISE EXCEPTION 'Role % retains direct or inherited access to public.%; reconcile privileges separately.', client_role.rolname, table_name;
            END IF;
        END LOOP;

        IF NOT EXISTS (SELECT 1 FROM pg_class WHERE oid = table_oid AND relrowsecurity)
            OR NOT has_table_privilege('postgres', table_oid, 'SELECT')
            OR NOT has_table_privilege('postgres', table_oid, 'INSERT')
            OR (table_name <> 'audit_logs' AND NOT has_table_privilege('postgres', table_oid, 'UPDATE')) THEN
            RAISE EXCEPTION 'Common Backend access verification failed for public.%.', table_name;
        END IF;
    END LOOP;

    FOREACH function_name IN ARRAY ARRAY[
        'common_backend_reject_audit_mutation', 'common_backend_guard_role_application',
        'common_backend_guard_notification_read_state'] LOOP
        function_oid := to_regprocedure(format('public.%I()', function_name));
        EXECUTE format('REVOKE ALL PRIVILEGES ON FUNCTION public.%I() FROM PUBLIC', function_name);
        FOR grantee_name IN
            SELECT DISTINCT pg_get_userbyid(acl.grantee)
            FROM pg_proc p
            CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) acl
            WHERE p.oid = function_oid AND acl.grantee <> 0
                AND acl.grantee <> 'postgres'::regrole
        LOOP
            EXECUTE format('REVOKE ALL PRIVILEGES ON FUNCTION public.%I() FROM %I', function_name, grantee_name);
        END LOOP;

        FOR client_role IN SELECT oid, rolname FROM pg_roles
            WHERE rolname IN ('anon', 'authenticated', 'service_role', 'authenticator')
        LOOP
            IF EXISTS (SELECT 1 FROM pg_roles reachable
                WHERE (pg_has_role(client_role.oid, reachable.oid, 'USAGE')
                    OR pg_has_role(client_role.oid, reachable.oid, 'SET'))
                AND has_function_privilege(reachable.oid, function_oid, 'EXECUTE')) THEN
                RAISE EXCEPTION 'Role % retains execution access to Common Backend trigger function %.', client_role.rolname, function_name;
            END IF;
        END LOOP;
    END LOOP;
END;
$common_backend_access$;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261127233441_AddCommonBackendWithSecurity', '10.0.15');

COMMIT;
