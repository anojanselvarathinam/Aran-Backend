CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'nearfix') THEN
        CREATE SCHEMA nearfix;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'nearfix') THEN
        CREATE SCHEMA nearfix;
    END IF;
END $EF$;

CREATE COLLATION nearfix.nearfix_service_category_name_ci (LOCALE = 'und-u-ks-level2',
    PROVIDER = icu,
    DETERMINISTIC = False
);

CREATE TABLE nearfix.service_categories (
    category_id uuid NOT NULL,
    name character varying(150) COLLATE nearfix.nearfix_service_category_name_ci NOT NULL,
    description text NULL,
    is_active boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT "PK_service_categories" PRIMARY KEY (category_id)
);

CREATE UNIQUE INDEX ux_service_categories_name ON nearfix.service_categories (name);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261121214713_InitialNearFixServiceCategories', '10.0.15');

COMMIT;
