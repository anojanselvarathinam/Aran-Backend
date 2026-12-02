# RescueLink disaster and relief APIs

Base route: `/api/rescuelink`. OpenAPI is served by ASP.NET Core in Development at `/openapi/v1.json` with JWT bearer security metadata. Swagger UI: `/swagger`. Postman: `docs/postman/RescueLink.postman_collection.json`. Frontend notes: `docs/frontend-integration.md`.

## Data and setup

- Configure `ConnectionStrings:Default` or `SUPABASE_DB_CONNECTION` with the PostgreSQL connection string.
- Configure `Authentication:JwtSigningKey` with at least 32 bytes and set issuer/audience when they are used by the issuer. JWTs must carry the authenticated user ID as `sub`/name identifier and the `Admin` role for administrator routes. Local/test tokens can be issued via `IJwtTokenService` (not a production identity replacement).
- Migration `RescueLinkDisasterRelief` is generated under `Infrastructure/Persistence/Migrations`. Apply only to an authorized isolated developer database after review (`dotnet ef database update`). No local PostgreSQL was available during generation, so the migration is reviewed but not applied. Never apply to shared Supabase without integration-lead approval.
- SOS, donations and delivery schemas/integrations are absent. `/admin/reports/sos` and `/admin/reports/donations-deliveries` return 501 until those data sources are integrated; dashboard identifies SOS as unavailable. See `docs/integration-blockers.md` for exact dependency owners and privacy rules.
- Relief approvals currently record requested supply lines and status history. Inventory reservation and delivery fulfillment require an inventory and delivery integration; no inventory or payment behavior is implied. `Approved` is a review decision; `PartiallyFulfilled` / `Fulfilled` are administrative workflow markers only and do not confirm stock allocation or delivery without Developer 02 logistics evidence. Duplicate status transitions return 409.

## Workflow notes

Preparedness content can be read at `GET /preparedness` when its parent disaster and guidance are both verified, published and not expired. Filtering is centralized in `IDisasterInformationService.ActivePublishedPreparednessQuery`. The requested API set has no preparedness create, update, verification or publication management endpoint. Create DTOs exist for future use but are unused. **Blocked pending scope approval:** do not add preparedness write routes without explicit authorization; seed guidance via approved database tooling until then.

Shelter evacuation guidance is informational and cannot guarantee route or evacuation safety. Users should follow local authority instructions. Public `GET /evacuation-guidance` returns only verified guidance for verified shelters, includes the safety disclaimer, and embeds a shelter summary without contact phone/name. Unverified guidance is omitted from public shelter detail responses. Admin `PUT /admin/shelters/{id}/evacuation-guidance` creates or replaces the one-to-one guidance record with multilingual content and source attribution.

Owner relief responses omit `adminNotes` and status-history actor/note fields. Admin responses include them. JSON request/response enums remain numeric.

## Available endpoints

- Disaster information: `GET /disasters`, `GET /disasters/{id}`, `GET /preparedness`, `POST /admin/disasters`, `PUT /admin/disasters/{id}`, `PATCH /admin/disasters/{id}/status`.
- Shelters: `GET /shelters`, `GET /shelters/{id}`, `GET /evacuation-guidance`, `POST /admin/shelters`, `PUT /admin/shelters/{id}`, `PUT /admin/shelters/{id}/evacuation-guidance`.
- Relief: `POST /relief-requests`, `GET /relief-requests/me`, `GET /relief-requests/{id}`, `PATCH /relief-requests/{id}`, `GET /admin/relief-requests`, `PATCH /admin/relief-requests/{id}/review`, `PATCH /admin/relief-requests/{id}/status`.
- Admin: `GET /admin/dashboard/summary`, `GET /admin/reports/sos`, `GET /admin/reports/relief`, `GET /admin/reports/donations-deliveries`.

## Verification snapshot (Developer 01 + local PostgreSQL)

- Build: succeeded with 0 errors after pinning `System.Security.Cryptography.Pkcs` 10.0.13. See `docs/security-and-database-readiness.md`.
- Unit tests: 41 passed.
- Integration tests: 8 passed (7 InMemory + 1 PostgreSQL-backed regression).
- PostgreSQL 19 local: migration `RescueLinkDisasterRelief` applied to `aran_rescuelink_test` (User Secrets; not Supabase).
- Live Development host (`http://localhost:5226`): OpenAPI/Swagger 200; admin 401/403/200; disaster/shelter/relief CRUD + privacy; SOS/donations 501.
- Production JWT: Issuer and Audience mandatory in Production; shared identity provider remains unresolved.
- Optional: `dotnet run --project scripts/DevTokenIssuer` writes Development JWTs to `%TEMP%\aran-dev-tokens.json` (values not committed).
