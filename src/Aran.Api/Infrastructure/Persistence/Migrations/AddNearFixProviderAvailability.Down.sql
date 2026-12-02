START TRANSACTION;
DROP TABLE nearfix.provider_reactivation_requests;

DROP TABLE nearfix.provider_reminder_attempts;

DROP TABLE nearfix.provider_inactivity_reminders;

ALTER TABLE nearfix.providers DROP CONSTRAINT ck_providers_deactivation_reason;

ALTER TABLE nearfix.providers DROP CONSTRAINT ck_providers_offline_cycle;

ALTER TABLE nearfix.providers DROP COLUMN deactivation_reason;

ALTER TABLE nearfix.providers DROP COLUMN inactivity_cycle_id;

ALTER TABLE nearfix.providers DROP COLUMN offline_since_utc;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261128190230_AddNearFixProviderAvailability';

COMMIT;
