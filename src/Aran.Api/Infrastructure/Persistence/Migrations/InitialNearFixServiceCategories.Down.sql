START TRANSACTION;
DROP TABLE nearfix.service_categories;

DROP COLLATION nearfix.nearfix_service_category_name_ci RESTRICT;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261121214713_InitialNearFixServiceCategories';

COMMIT;
