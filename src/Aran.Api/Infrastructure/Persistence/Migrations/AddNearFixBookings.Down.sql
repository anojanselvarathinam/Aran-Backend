START TRANSACTION;
DROP TABLE nearfix.booking_messages;

DROP TABLE nearfix.booking_status_history;

DROP TABLE nearfix.bookings;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261128200713_AddNearFixBookings';

COMMIT;
