START TRANSACTION;
DROP TABLE public.audit_logs;

DROP TABLE public.notifications;

DROP TABLE public.role_applications;

DROP FUNCTION public.common_backend_reject_audit_mutation();

DROP FUNCTION public.common_backend_guard_role_application();

DROP FUNCTION public.common_backend_guard_notification_read_state();

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261127233441_AddCommonBackendWithSecurity';

COMMIT;
