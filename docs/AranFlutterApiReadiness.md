# ARAN API readiness

## Implementation status

| Area | Status | Practical result |
|---|---|---|
| Forgot password / resend / verification | Implemented; focused automated tests passed | Separate recovery OTP, HMAC hash domain, 5-minute expiry, 60-second cooldown, 5-attempt limit, generic request responses and IP limits |
| Reset password | Implemented; focused automated tests passed | 10-minute hashed single-use authorization; atomic consumption; existing password policy; revokes mobile/Admin sessions and outstanding login OTP/reset authorizations |
| Mobile refresh/session restoration | Implemented; focused automated tests passed | 30-day absolute session, 15-minute access JWT, hashed rotating refresh credentials, replay revocation, current account/role checks, account locking and conditional writes |
| Logout | Implemented; focused automated tests passed | Existing endpoint handles mobile and Admin sessions separately; next authenticated request rejects revoked sessions |
| Provider professional application | Implemented; focused automated tests passed | Existing role application API stores specialization, experience, service area and description, with ownership and duplicate checks |
| Provider role approval/rejection | Implemented; focused automated tests passed | Existing Admin workflow, pending list/filter, new detail route, audited provider decisions and no self-review |
| NIC uploads and identity approval | Implemented in source; deployment blocked | Private storage interface fails closed until an approved encrypted store is configured. Human Admin review, audit and correction are implemented; migration and Provider provisioning remain pending |
| Registration OTP database protection | Corrective migration source completed; offline tests passed | Ownership, policy/RLS state, direct/effective/inherited client privileges and backend access verified; same protection for four new sensitive tables |
| PostgreSQL execution | Live database testing pending; APIs blocked by migrations | No migrations applied; shared Supabase was not accessed |
| SMTP delivery | Live SMTP testing pending | Existing sender reused; tests use fake mail delivery |
| Swagger | Isolated OpenAPI tests passed; live browser testing pending | New routes included in generated OpenAPI |
| Flutter Chrome | Source configuration implemented; live browser check pending | Exact Development origins `http://localhost:54321` and Angular `http://localhost:4200`; HTTPS certificate trust and isolated backend startup still required |
| Password policy and login abuse controls | Implemented; focused tests passed | Registration/reset accept 8–128 characters; login uses configurable 5-per-IP-per-60-second sliding window and generic 429 |
| OTP failed delivery retry | Implemented; focused tests passed | 30-second reservation after unsent delivery, 60-second cooldown after successful send; failed send preserves verification attempts |
| Unexpected exceptions | Generic fallback implemented; focused HTTP test passed | Sanitized 500 ProblemDetails; controller-specific and validation responses retained |
| Flutter emulator/device | Integration testing pending | Use host address and appropriate TLS/listener configuration in the integration guide |
| Guest | Implemented in source; deployment blocked | Five endpoints, hashed expiring sessions, transactional quota, request location and verified conversion. Guest migration and privacy/retention approval pending; see integration guide |

### ARAN-BE-003 provider identity change manifest

Created:

- `src/Aran.Api/Infrastructure/Persistence/Configurations/ProviderIdentityCaseConfiguration.cs`
- `src/Aran.Api/Infrastructure/Persistence/Entities/ProviderIdentityCase.cs`
- `src/Aran.Api/Services/ProviderIdentityService.cs`

Modified:

- `docs/AranFlutter.postman_collection.json`
- `docs/AranFlutterApiReadiness.md`
- `docs/AranFlutterIntegrationGuide.md`
- `src/Aran.Api/Configuration/DependencyInjection.cs`
- `src/Aran.Api/Infrastructure/Persistence/AranDbContext.cs`
- `src/Aran.Api/Infrastructure/Security/AuditChangeProtection.cs`
- `src/Aran.Api/Modules/Admin/UserManagement/AdminRoleApplicationsController.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/RoleApplicationService.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/RoleApplicationsController.cs`
- `tests/Aran.UnitTests/GuestPendingSchemaAssertions.cs`
- `tests/Aran.UnitTests/NearFixJobSwaggerTests.cs`
- `tests/Aran.UnitTests/RoleApplicationTests.cs`
- `tests/Aran.UnitTests/ServiceCategoryTests.cs`

Schema addition: one private `provider_identity_cases` table keyed to the existing role application, with owner/reviewer FKs, front/back opaque storage keys, SHA-256 content digests, media types, upload/submission/review timestamps, review status/reason and concurrency version; three indexes (owner, reviewer, status). The existing migration snapshot remains untouched. A separately approved migration must establish ownership, RLS/grants and isolated PostgreSQL tests. The private storage interface defaults to 503; no production document storage was simulated. Guest security and quota code was not changed.

Focused tests: the new NIC workflow tests passed 4/4, correction/Guest/default-storage/OpenAPI tests passed 4/4, legacy provider compatibility passed 3/3 and synthetic JPEG acceptance passed 1/1. Final complete isolated suite: **671 passed, 0 failed, 0 skipped** (`dotnet test aran-Backend.slnx --no-restore --logger 'console;verbosity=minimal'`, 8m31s). The 663-test baseline gained eight tests. No shared database, migration, external storage, frontend file or backup was touched.

### ARAN-BE-002 change manifest

Created:

- `src/Aran.Api/Controllers/GuestsController.cs`
- `src/Aran.Api/DTOs/GuestContracts.cs`
- `src/Aran.Api/Infrastructure/Persistence/Configurations/GuestConfiguration.cs`
- `src/Aran.Api/Infrastructure/Persistence/Entities/GuestAccount.cs`
- `src/Aran.Api/Infrastructure/Security/GuestAuthenticationHandler.cs`
- `src/Aran.Api/Services/GuestService.cs`
- `tests/Aran.UnitTests/GuestManagementTests.cs`
- `tests/Aran.UnitTests/GuestPendingSchemaAssertions.cs`

Modified:

- `src/Aran.Api/Configuration/DependencyInjection.cs`
- `src/Aran.Api/Infrastructure/Persistence/AranDbContext.cs`
- `src/Aran.Api/Program.cs`
- `tests/Aran.UnitTests/AuthenticationCompletionMigrationTests.cs`
- `tests/Aran.UnitTests/AuthenticationModelTests.cs`
- `tests/Aran.UnitTests/CommonBackendMigrationTests.cs`
- `tests/Aran.UnitTests/NearFixBookingMigrationTests.cs`
- `tests/Aran.UnitTests/NearFixJobMigrationTests.cs`
- `tests/Aran.UnitTests/NearFixJobSwaggerTests.cs`
- `tests/Aran.UnitTests/NearFixLifecycleMigrationTests.cs`
- `tests/Aran.UnitTests/ProviderAvailabilityMigrationTests.cs`
- `tests/Aran.UnitTests/ProviderServiceCoverageMigrationTests.cs`
- `tests/Aran.UnitTests/ProviderServicesMigrationTests.cs`
- `tests/Aran.UnitTests/ServiceCategoryTests.cs`
- `docs/AranFlutter.postman_collection.json`
- `docs/AranFlutterApiReadiness.md`
- `docs/AranFlutterIntegrationGuide.md`

Existing migration tests now assert exactly the four deferred Guest tables and six indexes as the pending model delta, preserving the existing schema contracts. The snapshot and migration files were not changed. Focused Guest/model/migration/OpenAPI run: **67 passed, 0 failed, 0 skipped**. Complete isolated suite: **663 passed, 0 failed, 0 skipped** (26 added to the 637 baseline), using `dotnet test aran-Backend.slnx --no-restore --logger 'console;verbosity=minimal'`; duration 4m29s. Backend compilation succeeded; `git diff --check` is clean. Guest quota, concurrency and emergency exemptions are tested with isolated SQLite; PostgreSQL locking, grants/RLS and real feature adapter integration remain untested. No database migration, shared database access, frontend edit, dependency change or Git write was performed. The three existing pending migration SQL files were preserved.

Role approval is distinct from identity verification. `identityVerificationStatus` comes from the provider identity case. Provider role approval requires an Approved identity case. An approved professional role alone does not grant mobile provider operations; an active, verified Provider record is also required. Direct registration as service_provider still leaves the account pending; use verified normal_user registration followed by the application workflow. Existing provider reactivation and unavailable category/provider write APIs were not enabled or rewritten.

## Endpoints added or changed

New:

- POST `/api/auth/forgot-password`
- POST `/api/auth/forgot-password/resend-otp`
- POST `/api/auth/forgot-password/verify-otp`
- POST `/api/auth/reset-password`
- POST `/api/auth/refresh`
- GET `/api/role-applications/provider-status`
- GET `/api/admin/role-applications/{id}`

Extended:

- POST `/api/auth/login` and POST `/api/auth/otp/verify`: non-Admin success now includes refreshToken and absoluteExpiresAtUtc; existing fields remain.
- POST `/api/auth/logout`: mobile-session revocation in addition to existing Admin behavior.
- POST `/api/role-applications`: required professional fields for service_provider applications.
- GET `/api/role-applications/me`, GET `/api/role-applications/{id}`, GET `/api/admin/role-applications`: professional fields; list filtering adds roleCode.
- PATCH `/api/admin/role-applications/{id}/approve` and `/reject`: professional detail eligibility and provider decision audit; identity state is preserved.
- JWT bearer validation now checks sessions on every authenticated request. Existing non-Admin tokens without a mobile session require fresh login after deployment.
- Registration/reset password minimum is now 8 characters; maximum remains 128. Login has no new password-length validation. Password-only accounts using short passwords face more guessing risk; unique strong passwords and the login limiter remain important.
- POST `/api/auth/login` now returns HTTP 429 after the configured per-IP threshold. Defaults are 5 attempts per 60 seconds; configure `Authentication__LoginRateLimit__PermitLimit` and `Authentication__LoginRateLimit__WindowSeconds`. Reverse proxies must be explicitly trusted before forwarded client addresses can be used.

Exact request/response JSON, errors, roles and permissions are in `AranFlutterIntegrationGuide.md`. No duplicate login/logout or provider approval workflow was created.

## Migration handoff

New migration: **`20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications`**.

- Previous source migration count: 25; new total: **26**.
- Known shared state supplied by owner: 11 applied, ending at `20261128200713_AddNearFixBookings`.
- Expected unapplied count after this change: **15**, assuming that supplied database state is unchanged. No connection was made to verify it.
- This integration readiness task adds no schema change or EF migration. An updated SQL handoff through the latest source migration is still required; take a database backup and test the script on isolated PostgreSQL 17 before any shared deployment.
- The migration adds four tables and four nullable application columns. Existing users/records are preserved. It hardens the existing registration OTP table in a new migration and adds an immutability trigger for submitted professional information.
- The new Up migration does not delete rows, tables or columns. Down removes the new structures and their data; registration OTP hardening deliberately remains. Do not use rollback as a data-preserving production recovery plan.
- Both `pending-migrations.sql` and `pending-migrations-v2.sql` remain unchanged. They do not contain this new migration. Existing migrations were not rewritten.
- Deployment requires the established `postgres` role with BYPASSRLS and ownership. Unexpected policies, column grants, inherited client privileges or backend access cause the security block to fail rather than silently grant access.
- The new migration is transactional. The existing v2 script has separate transaction blocks, so applying a sequence can leave earlier migrations committed after a later failure. Do not rerun a non-idempotent script blindly.
- Isolated PostgreSQL execution, backup/restore validation and effective-role verification remain pending. No claim of live migration readiness is made.

Offline EF verification completed: `dotnet ef migrations has-pending-model-changes --project src/Aran.Api --startup-project src/Aran.Api --no-build`, with `ARAN_EF_ALLOW_DATABASE_CONNECTION=NO`, reports no model changes. The installed EF CLI is 10.0.5 while the runtime is 10.0.15; the existing tool completed successfully and no upgrade was performed.

## Test results

- Initial recovery/mobile focused run: **22 passed, 0 failed**.
- Expanded focused run: **126 passed, 0 failed, 0 skipped**, covering recovery/mobile sessions, simultaneous refresh/reset attempts, role application HTTP tests, Admin sessions, corrective migration SQL and isolated OpenAPI.
- Two initial broader failures were outdated expectations for newly required provider data/model columns; those expectations were updated while retaining security assertions, then the expanded focused run passed.
- Integration readiness focused run: **50 passed, 0 failed, 0 skipped**; the subsequent in-flight resend test passed individually (**1 passed**).
- Final full suite: **637 passed, 0 failed, 0 skipped**. The previous baseline was 621 passing tests.
- Postman: **38 requests** checked for valid JSON bodies/URL variables; test scripts compiled and token extraction exercised with synthetic responses. No live API requests were made.

Concurrency tests use separate SQLite connections and the existing isolated test infrastructure. They exercise one-use behavior and session revocation but do not prove PostgreSQL locking, RLS or grants at runtime. PostgreSQL-specific row locking and privilege statements were reviewed/generated offline only. No tests were disabled or removed.

## Files created

Paths below are relative to the repository root:

- `src/Aran.Api/Infrastructure/Persistence/Entities/MobileAuthentication.cs`
- `src/Aran.Api/Infrastructure/Persistence/Configurations/MobileAuthenticationConfiguration.cs`
- `src/Aran.Api/Infrastructure/Security/AuthenticationLock.cs`
- `src/Aran.Api/Modules/Aran/Authentication/DTOs/PasswordRecoveryRequests.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Services/PasswordRecoveryService.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Controllers/PasswordRecoveryController.cs`
- `src/Aran.Api/Services/MobileSessionService.cs`
- `src/Aran.Api/Infrastructure/Persistence/Migrations/AuthenticationDataSecuritySql.cs`
- `src/Aran.Api/Infrastructure/Persistence/Migrations/20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications.cs`
- `src/Aran.Api/Infrastructure/Persistence/Migrations/20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications.Designer.cs`
- `tests/Aran.UnitTests/RecoveryAndMobileSessionTests.cs`
- `tests/Aran.UnitTests/AuthenticationCompletionMigrationTests.cs`
- `docs/AranFlutterIntegrationGuide.md`
- `docs/AranFlutterApiReadiness.md`
- `docs/AranFlutter.postman_collection.json`

## Files modified

- `src/Aran.Api/Program.cs`
- `src/Aran.Api/Configuration/DependencyInjection.cs`
- `src/Aran.Api/Services/IEmailOtpService.cs`
- `src/Aran.Api/Services/AdminSessionService.cs`
- `src/Aran.Api/Infrastructure/Security/EmailOtpService.cs`
- `src/Aran.Api/Infrastructure/Security/JwtTokenService.cs`
- `src/Aran.Api/Infrastructure/Persistence/AranDbContext.cs`
- `src/Aran.Api/Infrastructure/Persistence/Entities/RoleApplication.cs`
- `src/Aran.Api/Infrastructure/Persistence/Configurations/RoleApplicationConfiguration.cs`
- `src/Aran.Api/Infrastructure/Persistence/Migrations/AranDbContextModelSnapshot.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Interfaces/ILoginService.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Services/LoginService.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Services/EmailOtpVerificationService.cs`
- `src/Aran.Api/Modules/Aran/Authentication/Controllers/AuthenticationController.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/RoleApplicationDtos.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/IRoleApplicationService.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/RoleApplicationService.cs`
- `src/Aran.Api/Modules/Aran/RoleManagement/RoleApplicationsController.cs`
- `src/Aran.Api/Modules/Admin/UserManagement/AdminRoleApplicationsController.cs`
- `tests/Aran.UnitTests/AdminSessionTests.cs`
- `tests/Aran.UnitTests/RoleApplicationTests.cs`
- `tests/Aran.UnitTests/AuthenticationModelTests.cs`
- `tests/Aran.UnitTests/ServiceCategoryTests.cs`
- `tests/Aran.UnitTests/NearFixJobSwaggerTests.cs`

No new source folders, folder moves, dependency changes, account creation or Git operations were performed. Existing `.gitkeep` files and generated SQL files were preserved.

## Integration package and next manual steps

API origins: `https://localhost:7193`, `http://localhost:5226`; Swagger: `https://localhost:7193/swagger/index.html`; JSON: `https://localhost:7193/openapi/v1.json` (Development only).

Use `AranFlutterIntegrationGuide.md` for source-derived contracts, secure account creation instructions, Chrome/emulator/device setup and the ordered manual Swagger sequence. Import `AranFlutter.postman_collection.json` and select a private environment for credentials and extracted tokens. Test accounts are not claimed to exist.

Remaining blockers are an updated SQL handoff and owner-approved isolated migration run/backup verification, live SMTP verification, browser certificate trust and Flutter integration testing, approved encrypted private NIC storage, identity-case migration and Provider provisioning. Guest implementation is described in the integration guide; its separate migration, privacy decisions and feature integration remain pending.
