START TRANSACTION;
ALTER TABLE nearfix.providers DROP CONSTRAINT ck_providers_service_radius_km;

ALTER TABLE nearfix.providers DROP COLUMN service_radius_km;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261128175124_AddNearFixProviderServiceCoverage';

COMMIT;
