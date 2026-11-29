START TRANSACTION;
ALTER TABLE nearfix.providers ADD service_radius_km integer;

ALTER TABLE nearfix.providers ADD CONSTRAINT ck_providers_service_radius_km CHECK (service_radius_km IS NULL OR service_radius_km BETWEEN 1 AND 100);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261128175124_AddNearFixProviderServiceCoverage', '10.0.15');

COMMIT;
