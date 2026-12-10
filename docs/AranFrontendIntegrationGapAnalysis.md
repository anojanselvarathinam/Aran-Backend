# ARAN frontend integration gap analysis

Source audit on 2026-12-02 for `feature/nearfix-jobs`. See [BackendEndpointInventory.md](BackendEndpointInventory.md) for every current route and source path. This is a source and existing-test inspection, not verification against live PostgreSQL or either frontend codebase. The database was not accessed; the last reported state of 11 applied and 13 pending migrations is historical context, not a fresh measurement.

## Registration

| Requirement | Current backend evidence | Category and integration decision |
|---|---|---|
| Customer account with full name, email, mobile | `POST /api/auth/register` uses `RegisterRequest` (`Email`, `Password`, `DisplayName`, `Role`) in `src/Aran.Api/Modules/Aran/Authentication/DTOs/RegisterRequest.cs`. `normal_user` is the customer role. No mobile field is present. | **C/D.** Reuse registration for email/password; decide whether `DisplayName` satisfies full name, then add validated mobile capture if required. Coordinate the `normal_user` identifier with Flutter; do not create a parallel “customer” role by assumption. |
| Duplicate account validation and secure password hashing | `RegistrationService` checks normalized email and catches the PostgreSQL unique constraint; `PasswordHashingService` hashes passwords. `src/Aran.Api/Modules/Aran/Authentication/Services/RegistrationService.cs`. | **A.** Retain. Live constraint behavior still depends on applied migrations. |
| Terms and privacy acceptance | No fields or acceptance record in the registration DTO/service found. | **D.** Define consent text/version, timestamp and evidence requirements before implementation. |
| Registration OTP request, resend, verification, and activation | Current `POST /api/auth/otp/request` sends a **login** code for an existing active user; `/otp/verify` returns `LoginResponse` with an access token. `RegistrationService` creates `normal_user` accounts as active immediately. | **C/D.** A separate purpose-bound registration verification flow is required. Reusing the login OTP routes as registration verification would accidentally log the user in and would not establish deferred activation. Resend should be defined as part of that flow. |
| Registration success routes user to Login | `RegisterResponse` contains user ID, role, status and verification flag; registration does not issue a token. | **A** for no automatic login. Frontend navigation can use the current response, but the intended activation requirement remains unmet. |

## Authentication and sessions

| Requirement | Current backend evidence | Category and integration decision |
|---|---|---|
| Email/password login and JWT | `POST /api/auth/login` accepts `LoginRequest`; `LoginService` requires active account and current roles; `JwtTokenService` issues an access token. | **A.** Reuse. `LoginResponse.Roles` contains role codes; scope is enforced server-side by policies. |
| Mobile-user refresh, rotation, session restoration, revocation | `LoginResponse.RefreshToken` is populated for Admin sessions only. `POST /api/auth/admin/refresh` rotates Admin refresh tokens using persisted `AdminSessionService`. `POST /api/auth/logout` calls that Admin session service and rejects a normal-user token without an Admin session. No mobile-user refresh endpoint or persisted normal-user session flow was found. | **B/D.** Define a separate mobile session model and refresh/revoke contract. Preserve Admin inactivity, absolute-expiry and rotation rules; do not reuse Admin tokens or impose mobile restoration rules on Admin. |
| Forgot password, recovery OTP resend/verification, secure reset | No recovery-purpose endpoints or reset workflow found. Login OTP is not a recovery token. | **D.** Design purpose isolation, expiry, attempt limits, abuse protection and session invalidation before implementation. |
| Google, Apple and phone sign-in | No corresponding endpoints found. | **I.** Optional; separate owner approval and provider-specific security design. |

## Provider onboarding

| Requirement | Current backend evidence | Category and integration decision |
|---|---|---|
| Provider registration | Public `POST /api/auth/register` accepts `service_provider` and creates a pending account/role assignment. Pending accounts cannot log in through `LoginService`. | **B/C.** Clarify whether onboarding begins with an active `normal_user` account and a role application, or a pending provider account. The current direct registration path does not complete a usable provider onboarding cycle. |
| Specialization, experience, area and description | `ProviderSaveRequest` has categories, experience years, coordinates and description. `POST/PUT /api/providers` are intentionally blocked with 503. Provider service/coverage APIs work only for an eligible NearFix provider. | **H/D.** Reuse the existing model where suitable, then define an authorized self-service onboarding contract and service area semantics. Do not expose the guarded writes without ownership checks. |
| Private NIC front/back images | No secure upload/storage/retrieval contract for these documents found in provider onboarding. Public provider DTOs intentionally omit such images. | **D.** Decide storage, access controls, retention, review access and deletion policy before development. Never put private NIC URLs into public provider responses. |
| Initial identity verification, approve/reject, pending/approved/rejected status | `POST /api/role-applications` and Admin approve/reject handle `service_provider/nearfix` **role** applications; they do not perform NIC or Provider entity verification. `ProviderVerificationStatus` exists on the Provider model, but provider write/status endpoints are 503. `/api/admin/providers/reactivation-requests` handles previously verified providers returning after inactivity. | **B/D.** Build a distinct identity review workflow, coordinate role assignment and Provider status, and expose a private self-status read. Do not treat reactivation or role review as initial identity approval. |
| Server-side restrictions | `NearFixServiceProvider` policy and `NearFixServiceAccess` check role/account/Provider eligibility for existing NearFix operations. Public provider reads filter for active verified providers. | **A**, subject to live database verification and a complete onboarding path. |

## ARAN Home and shared identity

| Requirement | Current backend evidence | Category and integration decision |
|---|---|---|
| Authenticated profile | `GET/PUT /api/profiles/me` and `PATCH /api/profiles/me/image` expose display name and image, not a full account summary. | **C.** Reuse `/api/profiles/me`; do not duplicate it as `/api/users/me` merely to match a proposed frontend route. |
| Server-confirmed roles, account status, provider approval, permissions | Login returns role codes; `GET /api/roles` is a catalog, not the caller's assignments. Admin can read another user's assignments. No consolidated self endpoint returns current account status, role scopes, NearFix provider approval, and RescueLink permissions. | **D.** Define a current-user summary or extend an existing self contract after agreeing freshness and authorization semantics. A cached login role list is not an authoritative Home status check. |
| NearFix and RescueLink permissions | Policies for NearFix provider and RescueLink donor/volunteer exist in `Program.cs`. NearFix has extensive APIs. No RescueLink controller actions were found. | **A/D.** Keep commercial and humanitarian permissions separate; RescueLink operations require separate domain work. |

## Guest user management — future development

No Guest ID, guest refresh/session, usage-history, restoration, conversion, or guest-specific SOS/reporting endpoint was found. This is **I** until separately approved. The proposed combined three-use quota has an unresolved definition of counted activities and an emergency SOS exception; the owner must resolve that conflict before implementation. Guest access must not enable job creation, booking or payment.

## Contract differences to resolve with the frontend developer

1. **Role name:** backend customer role is `normal_user`, while frontend wording says “customer.” Treat this as a display/contract mapping decision.
2. **Registration DTO:** current fields are email, password, display name and role; mobile and consent are absent.
3. **OTP purpose:** existing OTP request/verify is login-only and verification signs in. Registration and recovery need separate purpose-bound contracts.
4. **Profile route:** `/api/profiles/me` exists; proposed `/api/users/me` does not. Prefer reuse or a carefully scoped extension.
5. **Provider onboarding:** a role application has `roleCode` and `reason`; it is not an identity application with specialization, NIC images or provider review. Existing provider write routes return 503.
6. **Refresh tokens:** only Admin refresh rotation and persisted Admin sessions exist. Mobile-user refresh/restoration/revocation must be designed separately.
7. **Payments:** the NearFix card flow uses synthetic card token/outcome inputs. A live payment gateway is a separate requirement and approval.

## Recommended development order

1. Confirm database readiness separately: approved migration plan, backup, schema version and data checks. This audit did not connect to the database.
2. Agree on customer role naming, mobile/consent fields and the registration activation state machine; implement purpose-bound registration OTP without automatic login.
3. Design and implement mobile-user refresh, restoration and logout, then recovery OTP and password reset. Keep Admin session behavior unchanged.
4. Define provider onboarding and private document review, then connect role approval to Provider verification and a self-status API. Preserve existing role application and reactivation routes.
5. Expose a fresh, server-authoritative Home identity/permission summary, reusing profile and role services.
6. Coordinate Flutter/Angular integration and contract tests. Address RescueLink, Guest and live payment work under separate approved scopes.

## Project owner decisions

- Is `DisplayName` the required legal/full name? Is mobile mandatory and unique?
- What evidence, version and retention are required for terms/privacy acceptance?
- Should all new customer accounts remain inactive until registration OTP verification?
- Should providers begin as active `normal_user` applicants, or as pending provider registrations?
- Who may review NIC documents, where are they stored, and how long are they retained?
- Which mobile session lifetime and device-revocation rules are required?
- Should Home use an expanded profile response or a separate self-summary endpoint?
- Which RescueLink features are in the next backend scope?
- For Guest use, which activities count toward the three-use allowance, and does emergency SOS bypass it?
- Is production card settlement in scope, and which payment provider is approved?

## Limits

This comparison is based on backend source and names of existing test suites. Frontend source, live PostgreSQL schema/data, deployment configuration and production behavior were not inspected. Only the isolated `NearFixJobSwaggerTests` was run (1 passed); no application service or full test suite was run in this audit.
