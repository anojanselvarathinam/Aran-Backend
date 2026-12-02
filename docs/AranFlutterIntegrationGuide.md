# ARAN Flutter integration guide

Source contracts for the current backend. No public deployment URL has been verified. Live PostgreSQL, SMTP, browser Swagger and Flutter testing remain pending; see `AranFlutterApiReadiness.md` for execution results and blockers. All JSON property names below use ASP.NET's camelCase serialization.

## Addresses and startup

| Purpose | Configured local URL |
|---|---|
| HTTPS origin (preferred) | `https://localhost:7193` |
| HTTP origin | `http://localhost:5226` |
| API prefix | `/api` |
| Swagger UI | `https://localhost:7193/swagger/index.html` |
| OpenAPI JSON | `https://localhost:7193/openapi/v1.json` |
| HTTP Swagger/OpenAPI | `http://localhost:5226/swagger/index.html`, `http://localhost:5226/openapi/v1.json` |

These ports come from `src/Aran.Api/Properties/launchSettings.json`. Swagger and OpenAPI are Development-only. `UseHttpsRedirection` may redirect HTTP requests to HTTPS; configure Flutter to use a trusted HTTPS endpoint rather than depending on redirects for browser preflights.

Prerequisites: existing .NET 10 SDK/dependencies, an owner-approved isolated PostgreSQL 17 database with the required schema and `postgres` backend role, and configured email delivery. This task did not install dependencies, create accounts or apply migrations. Startup opens a database probe in Development and starts existing background workers: configure the isolated connection before running the API. Do not run against shared Supabase for testing.

Use local secret configuration or environment variables, never Flutter code or tracked files, for:

| Environment key | Required value |
|---|---|
| `ConnectionStrings__DefaultConnection` | Owner-approved isolated PostgreSQL connection |
| `Jwt__Issuer`, `Jwt__Audience` | Matching backend validation values |
| `Jwt__SigningKey` | Canonical Base64 of at least 32 cryptographically random bytes |
| `Otp__HashingKey` | Independent canonical Base64 of at least 32 random bytes |
| `Smtp__Host`, `Smtp__Port` | Existing SMTP service; default port 587, STARTTLS |
| `Smtp__Username`, `Smtp__Password` | Authorized SMTP credentials supplied privately |

After the owner has approved and prepared the database, run:

```powershell
dotnet build aran-Backend.slnx --no-restore
dotnet run --project src/Aran.Api --no-restore --launch-profile https
```

Do not put real values in this guide or the collection. Trust the local development HTTPS certificate through the normal OS/.NET development certificate workflow; never disable Chrome security or globally disable TLS verification.

## Flutter devices and CORS

Chrome on the development computer uses API `https://localhost:7193`. Run Flutter with `flutter run -d chrome --web-port 54321`; the browser origin is `http://localhost:54321`. Development CORS allows that exact origin and Angular's default `ng serve` origin `http://localhost:4200`. It allows GET, POST, PUT, PATCH, DELETE and OPTIONS with Authorization and Content-Type headers. Production has an empty allowlist until exact deployed origins are configured through `Cors__AllowedOrigins__0` and subsequent entries. No wildcard or credentialed CORS is enabled. OPTIONS preflight is handled before HTTPS redirection; send actual API requests to HTTPS and trust the development certificate.

Android emulator reaches the host through `10.0.2.2`, not emulator `localhost`. Use `https://10.0.2.2:7193` only with a trusted development certificate valid for that host; the default localhost certificate is insufficient. HTTP `http://10.0.2.2:5226` also depends on HTTPS redirection and Android's development network policy. Configure transport trust deliberately in the frontend's own environment; no Flutter source was changed here.

A physical device needs the computer's LAN address, an API listener bound to that interface, an approved firewall rule, and a trusted certificate matching the address or local DNS name. The existing launch profile binds localhost. The owner can run with an appropriate `--urls` value after configuring TLS; `localhost` on the phone points to the phone. Native mobile clients do not require CORS, but still require transport trust and authentication.

## Authentication contract

Use `Content-Type: application/json`. Anonymous routes need no Authorization header. Protected routes require `Authorization: Bearer <accessToken>`.

| Method and route | Request JSON | Success |
|---|---|---|
| POST `/api/auth/register` | Registration below | 201 registration result |
| POST `/api/auth/register/verify-otp` | `{"email":"{{email}}","otp":"{{registrationOtp}}"}` | 200 message |
| POST `/api/auth/register/resend-otp` | `{"email":"{{email}}"}` | 202 generic message |
| POST `/api/auth/login` | `{"email":"{{email}}","password":"{{password}}"}` | 200 login/session result |
| POST `/api/auth/otp/request` | `{"email":"{{email}}"}` | 202 generic message |
| POST `/api/auth/otp/verify` | `{"email":"{{email}}","otp":"{{loginOtp}}"}` | 200 login/session result |
| POST `/api/auth/forgot-password` | `{"email":"{{email}}"}` | 202 generic message |
| POST `/api/auth/forgot-password/resend-otp` | `{"email":"{{email}}"}` | 202 generic message |
| POST `/api/auth/forgot-password/verify-otp` | `{"email":"{{email}}","otp":"{{recoveryOtp}}"}` | 200 reset authorization |
| POST `/api/auth/reset-password` | `{"resetToken":"{{resetToken}}","newPassword":"{{newPassword}}"}` | 204, empty body |
| POST `/api/auth/refresh` | `{"refreshToken":"{{refreshToken}}"}` | 200 mobile login/session result |
| POST `/api/auth/logout` | No body; current access token | 204, empty body |
| POST `/api/auth/admin/refresh` | `{"refreshToken":"{{adminRefreshToken}}"}` | 200 Admin refresh result |
| POST `/api/auth/admin/activity` | No body; Admin access token | 204, empty body |

Registration:

```json
{
  "email": "{{email}}",
  "password": "{{password}}",
  "displayName": "Development Customer",
  "role": "normal_user",
  "mobileNumber": "{{mobileNumber}}",
  "acceptTerms": true,
  "acceptPrivacy": true
}
```

Registration and reset passwords: 8–128 characters. The eight-character minimum increases exposure to password guessing compared with the previous twelve-character minimum; use strong, unique passwords, and rely on the login limiter as an additional control. Existing login passwords are not revalidated against this length rule. Email: valid address, maximum 254 characters. Display name: maximum 100 characters. Mobile: Sri Lankan mobile format `07XXXXXXXX`, `947XXXXXXXX` or `+947XXXXXXXX`; spaces and hyphens are normalized. Both consent flags must be true. Successful response:

```json
{"userId":"<uuid>","role":"normal_user","accountStatus":"pending","verificationRequired":true}
```

Registration verification returns `{"message":"Email verified. You can now log in if your account is approved."}`. It activates normal-user accounts. It does not return a token. Use Login next. Public Admin registration is prohibited. Direct service-provider registration remains pending even after email verification; the usable onboarding flow here is a verified `normal_user` account followed by a role application. Do not tell a direct provider registrant that OTP alone grants access.

Successful password login, login OTP verification, and mobile refresh return:

```json
{
  "userId": "<uuid>",
  "accessToken": "<jwt>",
  "tokenType": "Bearer",
  "expiresAtUtc": "<ISO-8601 UTC>",
  "roles": ["normal_user"],
  "refreshToken": "<opaque secret>",
  "absoluteExpiresAtUtc": "<ISO-8601 UTC>"
}
```

The existing fields are preserved; non-Admin logins now also return `refreshToken` and `absoluteExpiresAtUtc`. Admin login uses this same response shape but establishes an Admin session. Admin refresh returns the same token/expiry properties without `userId` or `roles`.

Forgot-password and recovery resend always return `202` with `{"message":"If the address is eligible, a recovery code will be sent."}` for well-formed addresses, including unknown, inactive and unverified accounts and delivery failures. This is not proof that mail was sent. Login request uses `{"message":"If the address is eligible, an OTP will be sent."}`; registration resend uses `{"message":"If the address is eligible, a registration code will be sent."}`.

Successful recovery OTP verification returns:

```json
{"resetToken":"<opaque single-use secret>","expiresAtUtc":"<ISO-8601 UTC>"}
```

Pass that token to reset-password, then discard it and navigate to Login. Password reset does not activate accounts or alter roles/provider approval. It revokes all current mobile and Admin sessions for the account, outstanding reset authorizations and login OTP. The old password must then fail.

## Expiry, rotation and storage

These are actual code values, not proposed configuration:

| Credential/rule | Implemented value |
|---|---|
| JWT access token | 15 minutes, capped by session expiry; validation clock skew 30 seconds |
| Mobile session/refresh absolute lifetime | 30 days from login; rotation does not extend it |
| Admin absolute lifetime | 24 hours |
| Admin inactivity timeout | 30 minutes; explicit `/admin/activity` updates activity |
| Recovery OTP | 5 minutes; 6 digits; maximum 5 failed attempts |
| Recovery resend cooldown | 60 seconds after successful sending; 30-second reservation after failed/in-flight SMTP delivery |
| Password reset authorization | 10 minutes; one use |
| Registration/login OTP | Existing 5 minutes / 5 attempts / 60 seconds after successful sending; 30-second failed-delivery reservation |
| Password login limiter | 5 requests per connection IP per 60 seconds by default; configure `Authentication__LoginRateLimit__PermitLimit` and `Authentication__LoginRateLimit__WindowSeconds` |
| Registration limiter | 5 requests per IP per minute |
| OTP send/resend limiter | 3 requests per IP per minute, shared policy |
| OTP verification, recovery reset and mobile refresh limiter | 10 requests per IP per 5 minutes, shared policy |
| Admin refresh/activity limiter | 12 / 20 requests per IP per minute |

OTP requests also have a shared 3-per-IP-per-minute limit. Failed SMTP delivery leaves the challenge unsent and the public response generic; HTTP 201/202 is not proof of delivery. Retry only after the 30-second reservation, and keep the successful-send 60-second cooldown. Login limiting uses the direct connection IP and ignores untrusted forwarded headers. Configure trusted proxies explicitly before deploying behind a reverse proxy, or all clients may share the proxy's quota.

Keep refresh tokens in platform secure storage, keep access tokens transient where possible, and never log secrets. On app restart, refresh the stored mobile token to restore the session. Save each replacement refresh token atomically. Serialize refresh calls: simultaneous refresh of the same credential is treated as replay, revoking the whole session. Invalid/replayed/expired refresh returns 401; clear local credentials and require login. Do not send Admin refresh tokens to the mobile route or vice versa.

Every real JWT-authenticated request checks persisted session and current account/role eligibility. Logout, reset, replay revocation, suspension, and role removal therefore take effect on the next request, not only at JWT expiry. An already executing request is not cancelled retroactively. Legacy non-Admin JWTs without a persistent mobile session must log in again after deployment.

## Provider application and review

Use the existing role application endpoints. No parallel account or approval system was added.

```json
{
  "roleCode": "service_provider",
  "reason": "I would like to provide local repair services.",
  "specialization": "Plumbing",
  "experienceYears": 3,
  "serviceArea": "Colombo",
  "professionalDescription": "Residential plumbing repairs and maintenance."
}
```

Send to `POST /api/role-applications` with the applicant token. All four professional fields are required for provider applications: specialization ≤150 characters, experience 0–80 years, service area ≤250, description ≤2000; reason ≤1000. Ownership comes from the token. Other roles must omit professional fields. Submission returns 201 with a Location header and:

```json
{
  "applicationId": "<uuid>", "roleCode": "service_provider", "scope": "nearfix",
  "reason": "I would like to provide local repair services.", "status": "Pending",
  "reviewNotes": null, "reviewedAt": null,
  "createdAt": "<UTC timestamp>", "updatedAt": "<UTC timestamp>",
  "specialization": "Plumbing", "experienceYears": 3, "serviceArea": "Colombo",
  "professionalDescription": "Residential plumbing repairs and maintenance."
}
```

| Method and route | Access and result |
|---|---|
| GET `/api/role-applications/me?status=Pending&roleCode=service_provider&page=1&pageSize=20` | Applicant's paged applications, 200 |
| GET `/api/role-applications/{id}` | Owner only, 200; another owner's ID is 404 |
| GET `/api/role-applications/provider-status` | Current user's application/identity/operational status, 200 |
| PATCH `/api/role-applications/{id}/withdraw` | Owner, empty body; pending → Withdrawn, 200 |
| GET `/api/admin/role-applications?status=Pending&roleCode=service_provider&page=1&pageSize=20` | Current Admin, pending list, 200 |
| GET `/api/admin/role-applications/{id}` | Current Admin, details, 200 |
| PATCH `/api/admin/role-applications/{id}/approve` | Admin; `{"reviewNotes":"Professional role approved."}`, 200 |
| PATCH `/api/admin/role-applications/{id}/reject` | Admin; `{"reviewNotes":"Applicant-visible reason required."}`, 200 |

Admin detail/list/decision results add `userId` and `reviewedBy` to the applicant result. Lists use `{"items":[...],"page":1,"pageSize":20,"totalCount":1}`. Status values: Pending, Approved, Rejected, Withdrawn. Duplicate pending applications or an already assigned role return 409. Administrators cannot review themselves. Provider decisions are audited using application ID/status; professional details and NIC data are not copied into audit values. Legacy applications without professional fields must be rejected with instructions to resubmit before they can be approved.

Provider status response:

```json
{"applicationId":"<uuid>","applicationStatus":"Pending","identityVerificationStatus":"Submitted","providerAccessEnabled":false,"nicSubmissionAvailable":false}
```

If no application exists, `applicationId` and `applicationStatus` are null. New applicants' identity status comes from the identity case: Pending, Submitted, CorrectionRequired, Approved or Rejected. Existing provisioned providers without a case retain the existing Provider verification status. `nicSubmissionAvailable` is true while a pending provider application is in draft/correction. Application approval assigns the role only after identity approval; it does not create/activate a Provider record or reactivate a deactivated provider. Operational access requires an active account, current provider role and an existing active, verified Provider record. Mobile JWTs omit the provider role until these checks pass.

**Deployment blocked:** the NIC endpoints and human review workflow are implemented, but private storage defaults to unavailable until an approved provider is configured. The schema migration and provider provisioning remain pending. Existing unavailable provider/category write endpoints remain unavailable. Do not represent role approval as completed provider onboarding.

## Other existing ARAN APIs

| Method and route | Request | Success contract |
|---|---|---|
| GET `/api/profiles/me` | None | 200 ProfileResponse below |
| PUT `/api/profiles/me` | `{"displayName":"Updated Name"}` | 200 ProfileResponse |
| PATCH `/api/profiles/me/image` | `{"profileImageUrl":"https://example.invalid/avatar.png"}` or explicit null to remove | 200 ProfileResponse; this public profile field must never contain NIC documents |
| GET `/api/roles` | None | 200 `[{"roleId":"<uuid>","roleCode":"normal_user","scope":"shared"}]` |
| GET `/api/admin/users/{userId}/roles` | Admin | 200 assigned-role array |
| POST `/api/admin/users/{userId}/roles` | Admin; `{"roleId":"<uuid>"}` | 201 assigned-role result; only normal_user/donor can be directly assigned |
| DELETE `/api/admin/users/{userId}/roles/{roleId}` | Admin | Intentionally unavailable: 409; Admin/self operations may return 403 |
| GET `/api/notifications?page=1&pageSize=20` | Current user | 200 notification page |
| GET `/api/notifications/unread-count` | Current user | 200 `{"count":0}` |
| PATCH `/api/notifications/{id}/read` | No body | 204, or 404 if not owned/found |
| PATCH `/api/notifications/read-all` | No body | 204 |
| GET `/api/admin/audit-logs` | Admin; optional filters below | 200 audit page |
| GET `/api/admin/audit-logs/{id}` | Admin | 200 audit row or 404 |

ProfileResponse: `{"displayName":"Name","profileImageUrl":null,"createdAt":"<UTC timestamp>","updatedAt":"<UTC timestamp>"}`. It does not currently return mobile/consent fields. Assigned role: `{"roleId":"<uuid>","roleCode":"normal_user","scope":"shared","assignedAt":"<UTC timestamp>"}`.

Notification row: `{"notificationId":"<uuid>","module":"Shared","title":"<text>","message":"<text>","notificationType":"AccountUpdated","referenceId":null,"isRead":false,"readAt":null,"createdAt":"<UTC timestamp>"}`. Notification and audit pages use the same items/page/pageSize/totalCount wrapper. Page defaults: 1 and 20; maximum page size 100.

Audit row: `{"auditId":"<uuid>","actorUserId":"<uuid or null>","module":"NearFix","action":"StatusChanged","entityType":"User","entityId":"<uuid or null>","oldValues":null,"newValues":{"applicationId":"<uuid>","applicationStatus":"Approved"},"createdAt":"<UTC timestamp>"}`. Optional audit query filters: actorUserId, module, action, entityType, entityId, from, to, page, pageSize. Existing NearFix business routes are listed in `BackendEndpointInventory.md` and live OpenAPI; that older inventory's authentication counts/status descriptions are superseded by this guide. Guest contracts are below; no RescueLink feature endpoints were developed here.

## Provider NIC and identity review — ARAN-BE-003

This source implementation reuses `POST /api/role-applications`, its existing professional fields, the applicant `provider-status` route and the Admin role application list/detail/review routes. The new private storage interface defaults to unavailable; upload and Admin image retrieval return 503 until an approved encrypted private storage implementation is configured. No bucket or live database was accessed. The one new `provider_identity_cases` table and its sensitive-table permissions also require a separately approved migration.

| Method and path | Who | Purpose |
| --- | --- | --- |
| GET `/api/role-applications/{id}/identity` | Active verified applicant | Document status; no image bytes or storage keys |
| PUT `/api/role-applications/{id}/identity/front` | Active verified applicant | Replace front via `multipart/form-data`, field `file` |
| PUT `/api/role-applications/{id}/identity/back` | Active verified applicant | Replace back via `multipart/form-data`, field `file` |
| POST `/api/role-applications/{id}/identity/submit` | Active verified applicant | Submit both images for human review |
| GET `/api/admin/role-applications/{id}/identity` | Active Admin | Review status and timestamps |
| GET `/api/admin/role-applications/{id}/identity/front` or `/back` | Active Admin | Stream private image with no-store and nosniff; audited |
| PATCH `/api/admin/role-applications/{id}/identity/approve` | Active Admin | Approve after human review |
| PATCH `/api/admin/role-applications/{id}/identity/reject` | Active Admin | Reject; JSON `{ "reviewNotes": "reason" }` |
| PATCH `/api/admin/role-applications/{id}/identity/correction` | Active Admin | Request correction; JSON `{ "reviewNotes": "reason" }` |

Use `Authorization: Bearer <registered or Admin access token>` as appropriate. The upload form field is exactly `file`; accepted content is JPEG or PNG with matching structural signatures, maximum 5 MiB per image by default (`ProviderIdentity:MaxImageBytes`, bounded to 1 KiB–20 MiB). Original filenames and client content type are ignored. Empty, oversized, malformed, duplicated front/back, unsupported, cross-user and unauthorized uploads are rejected. No permanent document URL or storage identifier appears in API responses. The storage key is a new 256-bit random value on each upload. Responses disable caching.

Example upload response:

```json
{"applicationId":"<uuid>","status":"Draft","frontUploaded":true,"backUploaded":false,"frontUploadedAtUtc":"2026-12-02T12:00:00Z","backUploadedAtUtc":null,"submittedAtUtc":null,"reviewedBy":null,"reviewedAtUtc":null,"reviewReason":null}
```

After both images, submission returns status `Submitted`. The Admin review response changes it to `Approved`, `Rejected` or `CorrectionRequired`, and records reviewer/time and any correction/rejection reason. Rejection and role rejection remain separate. Admin role approval of a provider application now requires approved identity, complete professional fields and an active account. Identity approval never assigns the role or creates a Provider record. Operational access still requires an assigned provider role and an active verified Provider record. The existing provider provisioning API remains unavailable; this is a separate production blocker. Existing customer permissions remain independent.

An Admin may request correction on a submitted or identity-approved case while the role application is pending. This clears approval; the applicant can replace documents and resubmit. Uploaded replacement keys supersede old references. Rejection is terminal for that case; a fresh provider application may be needed after the role application is rejected/withdrawn. Concurrent Admin decisions are serialized; only one submitted-case decision succeeds. Admin image access and review are recorded in the existing audit log using bounded event names and application ID, without image bytes or filenames.

Flutter provider screens currently keep NIC bytes locally. After verified normal-user registration and separate login, submit the existing professional application, upload front/back using the returned applicationId, call identity/submit, then poll `provider-status`/identity for review results. Handle 400 validation, 401/403 authorization, 409 transition conflicts and 503 storage unavailability. Never send the Guest token. In Swagger (`/swagger/index.html`), authorize Bearer, create a provider application, use the two multipart PUT operations, submit, then sign in separately as Admin to open the private images and make a human decision. Use synthetic images in isolated testing.

Production setup still needs owner approval for the encrypted private store, access and encryption keys, transport controls, retention/deletion and replacement cleanup, image consent, reviewer access policy and an isolated migration with RLS/grants. Current storage is a fail-closed interface; tests use an in-memory fake. No automatic identity checks or government verification are performed. Unreferenced old images and failed-write orphans require an approved cleanup policy. Direct access to sensitive database tables must be revoked from public and client roles in the future migration.

## Guest management — ARAN-BE-002

Implemented in source; deployment requires a separately approved Guest migration and database security review. No migration was generated or applied. Flutter currently uses a local `guest=true` navigation flag; it must integrate these contracts before relying on persistent guest identity.

| Method and path | Authentication | Success |
| --- | --- | --- |
| POST `/api/guests/session` | Anonymous; existing registration IP rate limit (5/minute) | 201; new identity and token |
| GET `/api/guests/me` | `Authorization: Guest <sessionToken>` | 200; restore identity, expiry and usage |
| GET `/api/guests/usage` | Guest | 200; used/remaining allowance |
| POST `/api/guests/location` | Guest | 200; saved location reference |
| POST `/api/guests/convert` | `Authorization: Bearer <mobileAccessToken>`; guest token in body | 200; linked identity, guest sessions revoked |

Create has no request body. Example response (token and UUID placeholders):

```json
{"guestId":"<uuid>","sessionToken":"guest.<64 random hex characters>","tokenType":"Guest","expiresAtUtc":"2027-01-01T00:00:00Z","usage":{"used":0,"remaining":3,"registrationRequired":false}}
```

`me` returns the same guestId, expiresAtUtc and usage, without the token. `usage` returns `{"used":0,"remaining":3,"registrationRequired":false}`. Persist the token in platform secure storage; never send it to NearFix or use it as a registered JWT. Restoration does not rotate or extend the 30-day absolute expiry. Invalid, expired, revoked or converted guest sessions return 401. Restore the saved session when reopening; do not create a fresh identity on each launch or retry. Creation is not idempotent; avoid concurrent create requests. Without an account/device identity, new anonymous identities cannot be tied reliably to the same person; the allowance is per server guest ID, not per human. The creation limiter is per process/IP; distributed abuse controls remain a deployment decision.

Location request (generate a UUID for each foreground request; timestamps must be current):

```json
{"requestReference":"<uuid>","latitude":6.9271,"longitude":79.8612,"accuracyMeters":12,"capturedAt":"2026-12-02T00:00:00Z"}
```

Response: `{"locationId":"<uuid>","requestReference":"<uuid>","receivedAtUtc":"2026-12-02T00:00:01Z"}`. Reusing a requestReference replaces that guest's location for that request. It does not grant access to another guest's record or bind a future feature operation automatically. Feature adapters must verify ownership when consuming a location reference. Latitude/longitude must be finite and within +/-90 and +/-180; accuracy is 0–100000 meters. Capture time must be within 24 hours past or five minutes future. Invalid inputs return 400 ProblemDetails. There is no location retrieval/list endpoint, background tracking or quota charge. Ownership always comes from the session, ignoring any client guestId.

Conversion body: `{"guestToken":"guest.<saved token>"}`. Response: `{"guestId":"<uuid>","userId":"<registered uuid>"}`. Complete registration, OTP verification and a separate login first. Both the current registered mobile session and guest credential are checked, including the active account and consumed registration verification record. Legacy accounts without that verification evidence cannot convert (403); an owner-approved legacy verification path is still required. No automatic login or new role is granted. All sessions for the converted guest are revoked, duplicate conversion fails (401), usage/location history remains attached to its original guest with a registered-user link, and no NearFix or RescueLink domain records are transferred. Do not reuse the guest token after success. Admin sessions cannot convert. Invalid registered sessions return 401.

### Future eligible feature adapters

There are no implemented eligible feature endpoints to attach yet and no public quota-increment endpoint. `GuestService.AcceptAsync` is the integration boundary. Trusted server feature code selects EligibleNonEmergency, Sos or EssentialHumanitarian; never bind that selection from client data. NearFix booking/job/payment routes continue requiring registered permissions. SOS and essential humanitarian operations bypass the allowance, including after three uses; this is tested at service level only and does not create an SOS endpoint.

For eligible requests, supply a bounded idempotency key and server-derived feature name and SHA-256 request fingerprint. The key is unique across the guest's features. A successful replay returns its accepted reference without re-executing the callback, including after quota exhaustion. Reuse with changed feature/payload/classification returns 409; fourth eligible acceptance returns 403 requiring registration/login. Failed callbacks and exceptions roll back writes and leave usage unchanged. Public information, restoration and locations do not consume allowance.

The acceptance callback must write the actual feature operation with the supplied DbContext and transaction, return a durable accepted reference only on success, and never commit its own transaction or perform external side effects. Use a transactional outbox for future external delivery. Do not use the service inside an existing transaction or with unrelated pending tracked changes. The guest row UPDATE serializes mutations across instances; a unique usage index backs up idempotency. Future integration tests must prove feature writes and quota commits are atomic on PostgreSQL and that server feature classification cannot be overridden by clients.

### Schema, privacy and deployment gates

- Four new public tables: `guest_accounts` (UUID PK, created time, used count 0–3, concurrency version, nullable registered-user link/conversion time); `guest_sessions` (UUID PK, guest FK, unique SHA-256 token hash, creation/expiry/revocation times); `guest_request_usage` (UUID PK, guest FK, unique guest/idempotency key, feature, request hash, accepted reference/time, quota flag); `guest_locations` (UUID PK, guest FK, unique guest/request reference, coordinates/accuracy/capture/receipt times).
- Six indexes, guest-child cascade FKs and restrictive converted-user FK. No existing table changes; existing migration snapshot and pending SQL are preserved. Tests require exactly this additive model delta until migration approval.
- The future migration must apply existing sensitive-table protections: backend ownership/access, RLS and revoked direct/inherited public/anon/authenticated privileges, with no public location/session/usage policies. EF mappings alone do not establish grants/RLS. Approve/generate/review the migration and test it against isolated PostgreSQL before deployment.
- No guest location retention/deletion/consent policy was found. Owner approval is required for the retention duration, conversion-history retention, consent wording, cleanup/access process and acceptance of the timestamp/session defaults. No automatic location deletion or cross-domain history transfer was invented. Resolve these before collecting production location data.
- Tokens and precise locations are never explicitly logged by this implementation and responses disable caching. Keep EF sensitive-data logging and proxy/body/header logging disabled or redacted; store Postman tokens privately. Use HTTPS. This change does not configure infrastructure logging or retention.

### Swagger and Flutter testing

After an approved isolated schema setup, use `/swagger/index.html` and `/openapi/v1.json`. Create a session; authorize the **Guest** scheme with the complete `Guest <token>` value for me/usage/location. For conversion, clear Guest authorization, authorize **Bearer** with a separately authenticated mobile access token and supply guestToken in JSON. Do not authorize both header schemes simultaneously. Postman's Guest group mirrors this flow; use a private environment for guestToken/accessToken and a fresh capturedAt timestamp. Existing CORS headers already allow Authorization and Content-Type.

Flutter must store/restore the guest token, display server usage, handle 401/403/409, request foreground location permission with appropriate consent, and clear guest credentials on conversion. Quota exhaustion must not hide emergency assistance. Feature integration, live PostgreSQL concurrency/RLS tests, migration/backup/restore testing and Flutter device/browser testing remain pending; no shared database was contacted.

## Errors and permissions

ASP.NET input validation returns 400 ValidationProblemDetails, for example `{"title":"One or more validation errors occurred.","status":400,"errors":{"NewPassword":["<validation message>"]}}`; runtime may add `type` and `traceId`. Domain failures use either `{"message":"..."}` or ProblemDetails `{"title":"...","status":409}` according to the endpoint. Do not assume every error body is JSON: authentication middleware 401/403 and several 404 responses may be empty.

| Status | Meaning |
|---|---|
| 400 | Malformed/invalid fields; registration OTP invalid/expired |
| 401 | Invalid login/recovery OTP/reset token/refresh token, or absent/invalid/revoked JWT |
| 403 | Valid authentication without current permission/ownership/account eligibility |
| 404 | Record missing or hidden by owner checks |
| 409 | Duplicate/stale application, concurrent review, disallowed role transition |
| 429 | Per-IP limiter rejected the request; includes generic login throttling message |
| 500 | Unexpected failure; generic ProblemDetails fallback or existing endpoint-specific response |
| 503 | Recovery verification/reset/mobile refresh or domain persistence temporarily unavailable |

Specific recovery errors are `Invalid or expired recovery code.` and `Invalid or expired reset token.`; mobile refresh uses `The mobile session is invalid or expired.` Existing login uses `Invalid email or password.` and login OTP uses `Invalid email or OTP.`

JWT role/scope pairs: normal_user/shared, admin/shared, service_provider/nearfix, donor/rescuelink, volunteer/rescuelink. Role claims do not replace persisted session and domain checks. Admin login/refresh uses its existing separate session store, inactivity policy and maximum two account restriction. Do not expose Admin credentials to ordinary mobile users.

## Postman and manual validation sequence

Import `AranFlutter.postman_collection.json` (v2.1), then create and select a private Postman environment. Set `baseUrl`, email/password/mobile variables privately; OTP variables must be entered from delivered mail. The collection contains placeholders only. Successful auth requests extract accessToken, refreshToken and expiry properties into the selected environment automatically; recovery verification extracts resetToken. Admin variables are separate from mobile variables. Never export an environment containing real secrets. Run requests individually: logout, withdraw, approve and reject are alternative state-changing steps, so this collection is not an unattended runner sequence. After reset, update the private password variable to the new value before logging in.

No development accounts were created or verified. Once migrations and SMTP are authorized and working in isolation:

1. Open Swagger at the configured URL. Register a unique mailbox you control as normal_user with a compliant password, mobile number and both consents.
2. Confirm login fails before verification. Read the real registration email, verify once, then log in. Confirm both access and refresh tokens are present.
3. Use Swagger Authorize with the access token. Read the profile, roles and notifications.
4. Refresh once, save both replacement tokens, then replay the old refresh token. Confirm the session is revoked and protected access fails. Log in again.
5. Request recovery, check generic 202 for an unknown address too, test cooldown/incorrect code, then verify the delivered recovery code. Reset with the returned token. Confirm old password fails, new password works, old sessions fail, and reset replay fails.
6. Submit a provider application, retrieve its details/status, and verify duplicate submission returns 409. Confirm no provider operational access is granted.
7. An already authorized Admin signs in separately, lists pending provider applications and reviews a different user's details. After an approved private store and migration are available, review submitted NIC images through the Admin identity routes, record an identity decision, then approve or reject the professional role application. Inspect the audit log. Identity and role decisions remain separate.
8. Log out and confirm both protected access and refresh fail. Test Chrome with the configured port and certificate trust after isolated migrations and SMTP are ready.

Do not create Admin accounts through these steps. Existing Admin setup is an owner-controlled process documented in `AdminSetup.md`. Database backup/restore verification and PostgreSQL transaction/privilege checks remain prerequisites for any shared deployment.
