START TRANSACTION;
DROP TABLE nearfix.provider_services;

DROP TABLE nearfix.services;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261128155037_AddNearFixProviderServices';

COMMIT;
