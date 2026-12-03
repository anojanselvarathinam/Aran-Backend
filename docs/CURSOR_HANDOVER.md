# ARAN Backend — Cursor Developer Handover

**Owner:** Developer 01
**Branch:** `feature/rescuelink-disaster-relief` (local only; not pushed)
**Assigned work:** RescueLink Modules 03, 04, 06 and Admin Module 12 — 23 routes
**Base route:** `/api/rescuelink`
**Stack:** .NET 10 / ASP.NET Core / EF Core 10 / Npgsql / PostgreSQL / JWT / OpenAPI

Status labels: **Implemented & verified** = handler + automated and/or live checks; **501 preserved** = route exists, external schema blocked; **Pending approval** = out of scope or needs team action.

Task allocation PDF: unavailable. Scope from this handover and master Developer 01 prompt.

## 1. Completion status (source of truth)

| Area | Status |
|------|--------|
| 23 route handlers | Present; response DTO projections (no EF cycle leaks) |
| Modules 03/04/06/12 | Implemented per assigned routes |
| Privacy | Owner relief omits `adminNotes` / history actor+note; public guidance omits contact phone/name; evacuation safety disclaimer |
| AuthZ | JWT bearer + `Admin` policy; ownership Forbid for cross-user relief |
| Exception handling | `ExceptionHandlingMiddleware` registered |
| OpenAPI | Bearer scheme via `AddAranOpenApi`; Swagger UI in Development |
| Local JWT mint | `IJwtTokenService` + `scripts/DevTokenIssuer` (not production IdP) |
| Migration | `20261202163506_RescueLinkDisasterRelief` applied to isolated `aran_rescuelink_test` |
| Shared Supabase | Untouched |
| Pkcs advisories | Pinned `System.Security.Cryptography.Pkcs` 10.0.13 |

## 2. All 23 endpoints

Enums in JSON bodies/responses are numeric unless noted. Invalid DTOs → 400. Missing token → 401. Non-admin on Admin routes → 403.

### Module 03 — Disaster Information

| # | Method / path | Auth | Status | Notes |
|---|----------------|------|--------|-------|
| 1 | `GET /disasters` | Public | Implemented & verified | Verified + Published + not expired; optional `category` |
| 2 | `GET /disasters/{id}` | Public | Implemented & verified | Same filters; else 404 |
| 3 | `GET /preparedness` | Public | Implemented & verified | Read-only; parent+guidance verified/published/not expired |
| 4 | `POST /admin/disasters` | Admin | Implemented & verified | Draft/Pending; `Created` Location `/admin/disasters/{id}` |
| 5 | `PUT /admin/disasters/{id}` | Admin | Implemented & verified | Expiry must be future when set |
| 6 | `PATCH /admin/disasters/{id}/status` | Admin | Implemented & verified | Sets verification + publication; audited |

**Disaster response (camelCase):**
`{ "id","titleEnglish","titleSinhala","titleTamil","contentEnglish","contentSinhala","contentTamil","category","sourceAttribution","verificationStatus","publicationStatus","createdAt","updatedAt","publishedAt","expiresAt" }`

### Module 04 — Shelters and Evacuation

| # | Method / path | Auth | Status | Notes |
|---|----------------|------|--------|-------|
| 7 | `GET /shelters` | Public | Implemented & verified | Verified and `availablePlaces > 0` |
| 8 | `GET /shelters/{id}` | Public | Implemented & verified | Verified only |
| 9 | `GET /evacuation-guidance` | Public | Implemented & verified | Disclaimer + verified guidance; no contact PII |
| 10 | `POST /admin/shelters` | Admin | Implemented & verified | Capacity ≥ availablePlaces |
| 11 | `PUT /admin/shelters/{id}` | Admin | Implemented & verified | Same validation |
| 12 | `PUT /admin/shelters/{id}/evacuation-guidance` | Admin | Implemented & verified | Upsert one-to-one guidance |

Never guarantees evacuation safety. Public guidance includes `safetyDisclaimer`.

### Module 06 — Relief Requests

| # | Method / path | Auth | Status | Notes |
|---|----------------|------|--------|-------|
| 13 | `POST /relief-requests` | User | Implemented & verified | Items + initial history atomic |
| 14 | `GET /relief-requests/me` | User | Implemented & verified | Owner DTOs only |
| 15 | `GET /relief-requests/{id}` | User/Admin | Implemented & verified | Owner or Admin; else 403 |
| 16 | `PATCH /relief-requests/{id}` | User | Implemented & verified | Corrections before final decision |
| 17 | `GET /admin/relief-requests` | Admin | Implemented & verified | Filters: status, urgency, from, to, take |
| 18 | `PATCH /admin/relief-requests/{id}/review` | Admin | Implemented & verified | Sets notes; Submitted→UnderReview |
| 19 | `PATCH /admin/relief-requests/{id}/status` | Admin | Implemented & verified | Permitted transitions only; 409 otherwise |

Assistance remains free. `PartiallyFulfilled` / `Fulfilled` are administrative markers — not delivery proof. Owner responses omit `adminNotes`.

### Module 12 — Dashboard and Reports

| # | Method / path | Auth | Status | Notes |
|---|----------------|------|--------|-------|
| 20 | `GET /admin/dashboard/summary` | Admin | Implemented & verified | EF aggregates; `sos: null` + `unavailableDatasets` |
| 21 | `GET /admin/reports/sos` | Admin | **501 preserved** | No SOS schema |
| 22 | `GET /admin/reports/relief` | Admin | Implemented & verified | Requested quantities only |
| 23 | `GET /admin/reports/donations-deliveries` | Admin | **501 preserved** | No Dev 02 schemas |

## 3. Database

| Item | Value |
|------|-------|
| Host / port | `localhost:5432` |
| Database / user | `aran_rescuelink_test` / `aran_test_user` |
| Secrets | User Secrets only (`ConnectionStrings:Default`, JWT); never commit |
| Helper | `scripts/set-local-db-secret.ps1` |
| Migration | `RescueLinkDisasterRelief` applied; 7 RescueLink tables + `__EFMigrationsHistory` |
| Design-time guard | Localhost + `aran_rescuelink_test` only |
| Supabase | No connection / no migration |

## 4. Auth and local tokens

- Required: `Authentication:JwtSigningKey` (≥32 UTF-8 bytes).
- Production also requires `Authentication:Issuer` and `Authentication:Audience`.
- Claims: `sub` / NameIdentifier; role `Admin` for admin routes.
- Local mint: `dotnet run --project scripts/DevTokenIssuer` → `%TEMP%\aran-dev-tokens.json` (not committed).

## 5. Verification evidence

| Check | Result |
|-------|--------|
| Build | 0 warnings / 0 errors (post–Pkcs pin) |
| Vulnerable packages | None reported (`dotnet list ... --vulnerable --include-transitive`) |
| Unit tests | 41 passed |
| InMemory integration | 8 tests covering all 23 route templates |
| PostgreSQL integration | 1 regression (`RescueLinkPostgresApiTests`, includes correction) |
| Live HTTP (prior run) | `http://localhost:5226` OpenAPI/Swagger, authz, CRUD, privacy, 501s |

Live host is not required for regression when InMemory + PG factories pass and source is unchanged.

## 6. External blockers (team action)

1. SOS schema/reporting contract → remove 501 on endpoint 21; populate dashboard `sos`.
2. Developer 02 donation/inventory/delivery contracts → endpoint 23; fulfillment evidence rules.
3. Preparedness write APIs → pending explicit scope approval (not in 23-route set).
4. Shared production identity provider → replace local HS256 mint for non-dev.
5. Integration-lead approval before shared Supabase migration.
6. Rotate `aran_test_user` password if ever echoed in a terminal; re-run secret helper.

Details: `docs/integration-blockers.md`, `docs/security-and-database-readiness.md`.

## 7. Documentation deliverables

- `docs/CURSOR_HANDOVER.md` (this file)
- `docs/rescuelink-disaster-relief.md`
- `docs/integration-blockers.md`
- `docs/frontend-integration.md`
- `docs/postman/RescueLink.postman_collection.json`
- `docs/security-and-database-readiness.md`

## 8. Git

- Branch: `feature/rescuelink-disaster-relief`
- No push / merge / PR from this workstream
- Preserve history; conventional local commits only

### Continuation rules

Reuse implementation; preserve `.gitkeep`; never bypass JWT/ownership; never fabricate stats; never apply shared Supabase migrations without approval; no humanitarian payments.

