namespace Aran.Api.Infrastructure.Persistence.Migrations;

internal static class NearFixJobSecuritySql
{
    internal const string Preflight = """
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
        """;

    // Adopt real accepted reservations without changing bookings or manufacturing
    // completed work. A null history actor explicitly identifies system adoption.
    internal const string AdoptAcceptedBookings = """
        INSERT INTO nearfix.jobs (job_id, booking_id, provider_id, status, created_at_utc, updated_at_utc)
        SELECT gen_random_uuid(), booking_id, provider_id, 'Pending', accepted_at_utc, accepted_at_utc
        FROM nearfix.bookings WHERE status = 'Accepted';
        INSERT INTO nearfix.job_status_history
            (history_id, job_id, previous_status, new_status, actor_user_id, created_at_utc)
        SELECT gen_random_uuid(), job_id, NULL, 'Pending', NULL, created_at_utc FROM nearfix.jobs;
        """;

    internal const string ProtectHistory = """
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
        """;

    internal const string GuardLifecycle = """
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
        """;

    internal const string DownPreflight = """
        LOCK TABLE nearfix.providers, nearfix.bookings, nearfix.jobs, nearfix.job_status_history
            IN SHARE ROW EXCLUSIVE MODE;
        DO $down_guard$
        BEGIN
            IF EXISTS (SELECT 1 FROM nearfix.jobs) OR EXISTS (SELECT 1 FROM nearfix.job_status_history) THEN
                RAISE EXCEPTION 'Refusing to destroy Jobs or history; Down is supported only before job data exists.';
            END IF;
            IF EXISTS (SELECT 1 FROM nearfix.bookings WHERE status = 'Accepted'
                GROUP BY provider_id HAVING count(*) > 1) THEN
                RAISE EXCEPTION 'Old booking uniqueness cannot be restored.';
            END IF;
        END $down_guard$;
        DROP TRIGGER trg_accepted_booking_requires_job ON nearfix.bookings;
        """;

    internal const string DropFunctions = """
        DROP FUNCTION nearfix.require_accepted_booking_job();
        DROP FUNCTION nearfix.require_job_history();
        DROP FUNCTION nearfix.reject_job_history_mutation();
        DROP FUNCTION nearfix.guard_job_lifecycle();
        """;
    internal const string RestrictAccess = """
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
                """;
}
