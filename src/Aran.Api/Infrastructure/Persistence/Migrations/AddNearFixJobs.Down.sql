START TRANSACTION;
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

DROP TABLE nearfix.job_status_history;

DROP TABLE nearfix.jobs;

ALTER TABLE nearfix.bookings DROP CONSTRAINT "AK_bookings_booking_id_provider_id";

CREATE UNIQUE INDEX ux_bookings_one_active_provider ON nearfix.bookings (provider_id) WHERE status = 'Accepted';

DROP FUNCTION nearfix.require_accepted_booking_job();
DROP FUNCTION nearfix.require_job_history();
DROP FUNCTION nearfix.reject_job_history_mutation();
DROP FUNCTION nearfix.guard_job_lifecycle();

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261129231339_AddNearFixJobs';

COMMIT;

