-- This resource is consumed only by AuthenticationMigrationReconciler, inside
-- its explicit EF Core transaction. Do not execute it separately.
--
-- The manually created Authentication baseline represented these two EF
-- unique indexes as PostgreSQL unique constraints. Convert each to the exact
-- standalone index shape modeled by EF. The replacement index is created in
-- the same transaction as the constraint drop, so uniqueness remains atomic
-- to other sessions and no table rows are changed.
-- The missing role_id index is created here so the baseline is physically
-- equivalent before EF records its history row. The following existing EF
-- migration validates that exact index and records its own history entry.
-- Revoke only the observed TRUNCATE grants on these five Authentication
-- tables; no other module/schema permissions are changed.

DO $authentication_baseline_normalization$
DECLARE
    object_oid oid;
    object_definition text;
    constraint_definition text;
    constraint_oid oid;
    actual_constraint_type text;
    required_constraint record;
    api_role text;
    auth_table text;
BEGIN
    FOR required_constraint IN
        SELECT * FROM (VALUES
            ('roles', 'roles_pkey', 'p', 'PRIMARY KEY (role_id)'),
            ('roles', 'roles_valid_role_scope', 'c', 'CHECK (role_code = ''admin''::text AND scope = ''shared''::text OR role_code = ''normal_user''::text AND scope = ''shared''::text OR role_code = ''service_provider''::text AND scope = ''nearfix''::text OR role_code = ''donor''::text AND scope = ''rescuelink''::text OR role_code = ''volunteer''::text AND scope = ''rescuelink''::text)'),
            ('user_credentials', 'user_credentials_pkey', 'p', 'PRIMARY KEY (user_id)'),
            ('user_credentials', 'user_credentials_user_fk', 'f', 'FOREIGN KEY (user_id) REFERENCES users(user_id) ON DELETE CASCADE'),
            ('user_credentials', 'credentials_password_hash_not_empty', 'c', 'CHECK (length(TRIM(BOTH FROM password_hash)) > 0)'),
            ('user_profiles', 'user_profiles_pkey', 'p', 'PRIMARY KEY (user_id)'),
            ('user_profiles', 'user_profiles_user_fk', 'f', 'FOREIGN KEY (user_id) REFERENCES users(user_id) ON DELETE CASCADE'),
            ('user_profiles', 'user_profiles_name_length', 'c', 'CHECK (length(display_name) <= 100)'),
            ('user_profiles', 'user_profiles_name_not_empty', 'c', 'CHECK (length(TRIM(BOTH FROM display_name)) > 0)'),
            ('user_roles', 'user_roles_pkey', 'p', 'PRIMARY KEY (user_id, role_id)'),
            ('user_roles', 'user_roles_role_fk', 'f', 'FOREIGN KEY (role_id) REFERENCES roles(role_id) ON DELETE RESTRICT'),
            ('user_roles', 'user_roles_user_fk', 'f', 'FOREIGN KEY (user_id) REFERENCES users(user_id) ON DELETE CASCADE'),
            ('users', 'users_pkey', 'p', 'PRIMARY KEY (user_id)'),
            ('users', 'users_login_not_empty', 'c', 'CHECK (length(TRIM(BOTH FROM login_identifier)) > 0)'),
            ('users', 'users_normalized_login_not_empty', 'c', 'CHECK (length(TRIM(BOTH FROM normalized_login_identifier)) > 0)'),
            ('users', 'users_valid_account_status', 'c', 'CHECK (account_status = ANY (ARRAY[''pending''::text, ''active''::text, ''inactive''::text, ''suspended''::text]))')
        ) AS expected(table_name, constraint_name, constraint_type, definition)
    LOOP
        SELECT constraint_data.oid,
               constraint_data.contype::text,
               regexp_replace(lower(pg_get_constraintdef(constraint_data.oid, true)), '\s+', ' ', 'g')
        INTO constraint_oid, actual_constraint_type, constraint_definition
        FROM pg_constraint AS constraint_data
        JOIN pg_class AS table_rel ON table_rel.oid = constraint_data.conrelid
        WHERE table_rel.oid = format('public.%I', required_constraint.table_name)::regclass
          AND constraint_data.conname = required_constraint.constraint_name;

        IF NOT FOUND
           OR actual_constraint_type <> required_constraint.constraint_type
           OR constraint_definition <> regexp_replace(lower(required_constraint.definition), '\s+', ' ', 'g') THEN
            RAISE EXCEPTION 'Unexpected Authentication baseline constraint %.%; refusing reconciliation.',
                required_constraint.table_name, required_constraint.constraint_name;
        END IF;
    END LOOP;

    SELECT oid INTO object_oid FROM pg_class WHERE oid = to_regclass('public.roles_role_code_key');
    SELECT pg_get_constraintdef(oid, true) INTO constraint_definition
    FROM pg_constraint
    WHERE conrelid = 'public.roles'::regclass
      AND conname = 'roles_role_code_key'
      AND contype = 'u';

    IF constraint_definition IS NOT NULL THEN
        IF regexp_replace(constraint_definition, '\s+', ' ', 'g') <> 'UNIQUE (role_code)' THEN
            RAISE EXCEPTION 'Unexpected roles_role_code_key definition; refusing baseline normalization.';
        END IF;
        ALTER TABLE public.roles DROP CONSTRAINT roles_role_code_key;
        CREATE UNIQUE INDEX roles_role_code_key ON public.roles USING btree (role_code);
    ELSIF object_oid IS NOT NULL THEN
        object_definition := regexp_replace(pg_get_indexdef(object_oid), '\s+', ' ', 'g');
        IF object_definition <> 'CREATE UNIQUE INDEX roles_role_code_key ON public.roles USING btree (role_code)' THEN
            RAISE EXCEPTION 'Unexpected roles_role_code_key index; refusing baseline normalization.';
        END IF;
    ELSE
        RAISE EXCEPTION 'roles_role_code_key is missing; refusing baseline normalization.';
    END IF;

    object_oid := to_regclass('public.users_normalized_login_identifier_key');
    constraint_definition := NULL;
    SELECT pg_get_constraintdef(oid, true) INTO constraint_definition
    FROM pg_constraint
    WHERE conrelid = 'public.users'::regclass
      AND conname = 'users_normalized_login_identifier_key'
      AND contype = 'u';

    IF constraint_definition IS NOT NULL THEN
        IF regexp_replace(constraint_definition, '\s+', ' ', 'g')
            <> 'UNIQUE (normalized_login_identifier)' THEN
            RAISE EXCEPTION 'Unexpected users_normalized_login_identifier_key definition; refusing baseline normalization.';
        END IF;
        ALTER TABLE public.users DROP CONSTRAINT users_normalized_login_identifier_key;
        CREATE UNIQUE INDEX users_normalized_login_identifier_key
            ON public.users USING btree (normalized_login_identifier);
    ELSIF object_oid IS NOT NULL THEN
        object_definition := regexp_replace(pg_get_indexdef(object_oid), '\s+', ' ', 'g');
        IF object_definition <>
            'CREATE UNIQUE INDEX users_normalized_login_identifier_key ON public.users USING btree (normalized_login_identifier)' THEN
            RAISE EXCEPTION 'Unexpected users_normalized_login_identifier_key index; refusing baseline normalization.';
        END IF;
    ELSE
        RAISE EXCEPTION 'users_normalized_login_identifier_key is missing; refusing baseline normalization.';
    END IF;

    object_oid := to_regclass('public."IX_user_roles_role_id"');
    IF object_oid IS NULL THEN
        CREATE INDEX "IX_user_roles_role_id" ON public.user_roles USING btree (role_id);
    ELSE
        object_definition := regexp_replace(pg_get_indexdef(object_oid), '\s+', ' ', 'g');
        IF object_definition <>
            'CREATE INDEX "IX_user_roles_role_id" ON public.user_roles USING btree (role_id)' THEN
            RAISE EXCEPTION 'Unexpected IX_user_roles_role_id definition; refusing baseline normalization.';
        END IF;
    END IF;

    FOREACH auth_table IN ARRAY ARRAY['users', 'roles', 'user_roles', 'user_credentials', 'user_profiles'] LOOP
        EXECUTE format('REVOKE TRUNCATE ON TABLE public.%I FROM PUBLIC, anon, authenticated, service_role', auth_table);
        FOREACH api_role IN ARRAY ARRAY['anon', 'authenticated', 'service_role'] LOOP
            IF has_table_privilege(api_role, format('public.%I', auth_table), 'TRUNCATE') THEN
                RAISE EXCEPTION 'Role % retains TRUNCATE on public.%; refusing baseline normalization.', api_role, auth_table;
            END IF;
        END LOOP;
    END LOOP;
END
$authentication_baseline_normalization$;
