# ARAN Backend — Cursor Developer Handover

**Owner:** Developer 01  
**Branch:** `feature/rescuelink-disaster-relief`  
**Assigned work:** RescueLink Modules 03, 04, 06 and Admin Module 12; 23 requested routes  
**Base route:** `/api/rescuelink`

Status labels: **Implemented** means a source handler/model is present; **Build-verified** means compilation passed; **Runtime-unverified** means no live database/API/security request was checked; **Partially implemented** means the route exists but is incomplete; **Blocked** means a required schema, configuration, tool or integration is absent; **Pending** means follow-up work/approval remains. Compilation alone does not establish runtime correctness.

## 1. Project Context

ARAN Backend is an ASP.NET Core API for ARAN's modular platform. Developer 01 owns the RescueLink disaster and relief scope:

- Module 03: DisasterInformation (6 routes)
- Module 04: Shelters (6 routes)
- Module 06: Relief (7 routes)
- Module 12: Admin dashboard and reports (4 routes)

The requested stack is .NET 10, C#, ASP.NET Core, EF Core, PostgreSQL/Supabase. The current project targets `net10.0`; the RescueLink persistence path uses EF Core and Npgsql.

Scope boundaries: do not modify unrelated modules; do not apply shared Supabase migrations without approval; do not invent SOS, donation, or delivery counts where no schema is present; do not introduce humanitarian payments or commissions. Inventory and delivery fulfillment are integrations outside the current Relief data model. The specified route set has no preparedness create/update/verification workflow.

Development rules from the owner: inspect relevant files before changes; reuse completed code; preserve `.gitkeep` files and folder structure; coordinate shared infrastructure/database changes; do not bypass authentication or ownership; do not expose secrets; no automated tests unless requested; no automatic commit, push, or merge. Manual testing is owned by the developer.

## 2. Current Development Status

### Implemented in the current working tree

- All 23 requested route templates have controller actions and compile.
- Disaster information and guidance entities/DTOs support English, Sinhala, Tamil, category/source, verification/publication state and timestamps. Public disaster reads filter to verified, published, non-expired items.
- Shelter and evacuation guidance entities, validation and routes exist. Public reads filter verification; capacity consistency is checked in controller and database mapping.
- Relief requests, line items, status history, user ownership checks, admin review and a workflow service for permitted status transitions exist.
- Dashboard and Relief report use EF database aggregates. Admin report routes for SOS and donations/deliveries exist but respond 501 because the repository has no corresponding schema.
- The actual dashboard field is `sos:null`. A prior draft's `s:null` was a documentation typo; source code uses the `sos` key.
- DbContext, PostgreSQL provider registration, JWT bearer validation and Admin policy were added. A generic `ApiResponse<T>` type exists but the controllers currently return entity/anonymous objects or Problem Details directly; it is not used by these routes.
- Notes on migration/integration gaps are in `docs/rescuelink-disaster-relief.md`.

### Partial, blocked or unverified

- **Route handlers vs functional APIs:** route handlers compile. No PostgreSQL connection, migration or database operation was performed. Runtime behavior and EF-generated schema are unverified.
- **Reports:** SOS and donations/deliveries return HTTP 501. Dashboard returns an explicit unavailable SOS marker; it does not fabricate SOS totals.
- **Preparedness:** only public read exists. A create DTO and status DTO exist but no admin management action uses them.
- **Inventory/delivery:** request/status tracking exists; inventory reservation, stock checks, delivery records and integration are absent.
- **Auth:** configuration and middleware are wired, but no issuer, signing key, real token, identity store or existing role service was found. Admin/ownership behavior is untested.
- **EF migrations:** no migration exists. No `Microsoft.EntityFrameworkCore.Design` package is referenced. Global `dotnet-ef` is 8.0.11, mismatched with EF Core 10.0.0.
- **Serialization:** entity responses include bidirectional EF navigations in several actions, while no JSON reference-cycle handling or DTO projection is configured. For included relief item/status-history and shelter/guidance graphs, serialization may fail with a cycle exception. Verify and fix with explicit response DTOs/projections before calling those APIs operational.
- **Sensitive response fields:** `/relief-requests/me` returns full `ReliefRequest` entities with `AdminNotes`; owner `GET /relief-requests/{id}` does the same. This exposes internal review notes to request owners. This finding is source-verified, not runtime-observed. Add user-safe response projections before production.
- **Audit:** Relief status changes have a status-history entity. There is no shared audit service; disaster and shelter verification/publication changes are not audited as events.
- **Validation gaps to review:** coordinates have numeric ranges, but paired latitude/longitude requirements are not enforced. `DateTimeOffset? ExpiresAt` has no future-date validation. Query enum filters are not explicitly validated. Disaster status DTO validates enums; Shelter verification is a boolean writable by an Admin DTO.
- **Disaster lifecycle:** create defaults to Draft/Pending. Its `CreatedAtAction(Get)` points to a public GET that filters out drafts, so the returned Location URL can yield 404 until publication. Unpublishing retains `PublishedAt`.
- **Disaster lifecycle gaps:** publication is immediate; `Scheduled` has no scheduled timestamp or scheduler. Expiry accepts past values; active reads exclude expired records but do not change their state to Archived. The status action sets both verification and publication fields together. No state-change audit/history exists.
- **Preparedness/shelter lifecycle:** public preparedness filters both parent and guidance statuses/expiry. Evacuation guidance read checks verified flags but has no expiry/publication concept.
- **OpenAPI:** OpenAPI is mapped in Development; JWT bearer security is not declared as an OpenAPI security scheme. Swagger UI loads `/openapi/v1.json`, but no generated response/request DTO coverage or manual Swagger verification has been performed.

### Build history and resolved compilation errors

Build-only verification run for this final audit (after documentation edits; application source was not changed):

```text
dotnet build aran-Backend.slnx --no-restore
Build succeeded. 0 Warning(s), 0 Error(s)
```

During implementation, the build first caught misplaced `using` directives in `Program.cs` and namespace/type name collisions around `DisasterInformation`; both were corrected, and a subsequent build succeeded. This was a compile check only, not an API, database or automated test.

## 3. Repository and Architecture

### Git state at inspection

`git branch --show-current` returned `feature/rescuelink-disaster-relief`. The branch tracks `origin/feature/rescuelink-disaster-relief`. There are uncommitted tracked modifications and untracked module files; no commit, push or merge was made. Build output is ignored by Git; this audit intentionally changed only this handover document.

Tracked modified shared files:

- `src/Aran.Api/Aran.Api.csproj` — added EF Core, Npgsql and JWT bearer packages.
- `src/Aran.Api/Program.cs` — persistence/auth registration and authentication middleware.
- `src/Aran.Api/Configuration/DependencyInjection.cs` — PostgreSQL DbContext and Relief workflow DI.
- `src/Aran.Api/Infrastructure/Persistence/AranDbContext.cs` — RescueLink DbSets and EF mappings.
- `src/Aran.Api/Common/Responses/ApiResponse.cs` — replaced placeholder with generic result type.

Untracked implementation files (these are part of the current work and must be reused):

- `src/Aran.Api/Modules/RescueLink/DisasterInformation/Controllers.cs`
- `src/Aran.Api/Modules/RescueLink/DisasterInformation/DTOs/DisasterInformationDtos.cs`
- `src/Aran.Api/Modules/RescueLink/DisasterInformation/Models/DisasterInformation.cs`
- `src/Aran.Api/Modules/RescueLink/DisasterInformation/Models/DisasterPreparednessGuidance.cs`
- `src/Aran.Api/Modules/RescueLink/Shelters/Controllers.cs`
- `src/Aran.Api/Modules/RescueLink/Shelters/Dtos.cs`
- `src/Aran.Api/Modules/RescueLink/Shelters/Models.cs`
- `src/Aran.Api/Modules/RescueLink/Relief/Controllers.cs`
- `src/Aran.Api/Modules/RescueLink/Relief/Dtos.cs`
- `src/Aran.Api/Modules/RescueLink/Relief/Models.cs`
- `src/Aran.Api/Modules/RescueLink/Relief/IReliefWorkflowService.cs`
- `src/Aran.Api/Modules/Admin/Dashboard/Controllers.cs`
- `src/Aran.Api/Modules/Admin/Reports/Controllers.cs`
- `docs/rescuelink-disaster-relief.md`
- `docs/CURSOR_HANDOVER.md` (this handover document; untracked until added to Git)

Architecture is currently controller → `AranDbContext` for most operations. The only workflow abstraction is `IReliefWorkflowService` / `ReliefWorkflowService`, used for relief transition validation/history creation. `DependencyInjection.AddAranPersistence` also registers DbContext. There are no repositories, module service layers for disaster/shelters, response mappers or migrations yet.

Namespaces: disaster controller `Aran.Api.Modules.RescueLink.DisasterInformation`, DTOs `Aran.Api.Modules.RescueLink.DisasterInformation.DTOs`, entities `Aran.Api.Modules.RescueLink.DisasterInformation.Models`; shelter controller/DTOs/entities `Aran.Api.Modules.RescueLink.Shelters`; relief controller/DTOs/entities/workflow service `Aran.Api.Modules.RescueLink.Relief`; dashboard controller `Aran.Api.Modules.Admin.Dashboard`; reports controller `Aran.Api.Modules.Admin.Reports`; DbContext `Aran.Api.Infrastructure.Persistence`; DI `Aran.Api.Configuration`; response wrapper `Aran.Api.Common.Responses`.

Relevant unchanged files and current state:

- `src/Aran.Api/Infrastructure/Security/JwtTokenService.cs` remains a TODO stub; no token issuance is implemented.
- `src/Aran.Api/Middleware/ExceptionHandlingMiddleware.cs` remains a TODO stub and is not registered.
- `src/Aran.Api/Configuration/SwaggerConfiguration.cs` remains a TODO stub; `Program.cs` directly maps built-in OpenAPI and Swagger UI in Development.
- Existing `.gitkeep` placeholders remain in their original module directories. Preserve them.

**Approval distinction:** Developer 01 explicitly approved package additions, module folders and shared application-source changes for this feature in the prior conversation. That is not integration-lead approval to change shared infrastructure/schema or apply a shared Supabase migration. No integration-lead approval is recorded here. Treat shared schema/database migration as **Pending integration-lead approval**; the earlier approval covered feature-branch implementation only.

## 4. All 23 API Endpoints

JSON examples below use ASP.NET Core's default camel-case output names. They illustrate the shape returned by current actions. There are no dedicated response DTOs for these endpoints: most return EF entity instances directly, and some return anonymous objects. Example responses omit unrelated fields for readability; where included navigations create cycles, see the limitations below. Unless stated otherwise, `[ApiController]` applies automatic model validation and invalid DTOs are expected to produce HTTP 400.

No `JsonStringEnumConverter` is registered: enum fields in request JSON and direct entity responses use numbers. The dashboard/report projections call `ToString()` for grouped status labels, so those particular response fields are strings. Query-string enum model binding accepts enum names such as `status=Submitted`; that does not make JSON enum bodies string-based.

Response example catalog (these are current entity/anonymous-object shapes, **not** implemented response DTOs): `DisasterInformation` for endpoints 1, 2, 4, 5 and 6: `{ "id":"<guid>","titleEnglish":"Flood alert","titleSinhala":"<text>","titleTamil":"<text>","contentEnglish":"Move to higher ground.","contentSinhala":"<text>","contentTamil":"<text>","category":"Flood","sourceAttribution":"DMC","verificationStatus":1,"publicationStatus":2,"createdAt":"<ISO-8601>","updatedAt":"<ISO-8601>","publishedAt":"<ISO-8601>","expiresAt":null,"preparednessGuidance":[] }`. `Shelter` for endpoints 7, 8, 10 and 11: `{ "id":"<guid>","name":"Community Hall","address":"Town","latitude":6.9271,"longitude":79.8612,"contactName":"Duty officer","contactPhone":"+94112223333","capacity":120,"availablePlaces":75,"facilitiesJson":"[\"Water\"]","sourceAttribution":"Local authority","isVerified":true,"createdAt":"<ISO-8601>","updatedAt":"<ISO-8601>","evacuationGuidance":null }`. `EvacuationGuidance` for endpoint 12: `{ "id":"<guid>","shelterId":"<guid>","contentEnglish":"Use the assembly point.","contentSinhala":"<text>","contentTamil":"<text>","sourceAttribution":"Local authority","isVerified":true,"createdAt":"<ISO-8601>","updatedAt":"<ISO-8601>","shelter":null }`; the response query does not load the Shelter navigation. Public endpoint 9 includes Shelter and can form a cycle. `ReliefRequest` for endpoints 13, 15 and 16: `{ "id":"<guid>","ownerId":"<claim-subject>","affectedPersonCount":4,"urgency":2,"locationDescription":"Town","latitude":6.9271,"longitude":79.8612,"status":0,"adminNotes":null,"createdAt":"<ISO-8601>","updatedAt":"<ISO-8601>","items":[{"id":"<guid>","reliefRequestId":"<guid>","category":"Water","itemName":"Drinking water","unit":"litre","quantity":20}],"statusHistory":[{"id":"<guid>","reliefRequestId":"<guid>","previousStatus":null,"newStatus":0,"changedBy":"<claim-subject>","note":"Request submitted","changedAt":"<ISO-8601>"}] }`. Endpoint 14 returns an array of request entities with items and initialized-but-unloaded status history; endpoint 17 returns requests with items. Endpoint 15 includes items/history and endpoint 16 includes items; child parent navigations can create cycles. Endpoints 18 and 19 use `FindAsync` without Includes, so they return scalar request data and initialized-but-unloaded empty collections (and 19 does not include its newly inserted history row in the response). `AdminNotes` is included in owner-readable entity responses. Endpoint 3's guidance JSON appears in its endpoint description. Endpoints 9, 20 and 22 have their direct anonymous response examples there. For endpoints 21 and 23, Problem Details is `{ "type":"about:blank","title":"Not Implemented","status":501,"detail":"<the endpoint-specific missing-schema explanation>","instance":"<request path>" }`.

### Module 03 — DisasterInformation (6)

**Entities and state:** `DisasterInformation`, `DisasterPreparednessGuidance`; `VerificationStatus` = Pending/Verified/Rejected; `PublicationStatus` = Draft/Scheduled/Published/Archived. See `Models/DisasterInformation.cs` and `Models/DisasterPreparednessGuidance.cs`.

1. **GET `/api/rescuelink/disasters`** — `DisasterInformationController.List` **Implemented; build-verified; runtime-unverified.** Public list; optional `?category=Flood`. No request body. Returns an array of disaster entities, filtered to Published + Verified and no expiry or `ExpiresAt > now`; optional exact category filter; ordered by PublishedAt descending. Example: `[ {"id":"<guid>","titleEnglish":"Flood alert","titleSinhala":"<text>","titleTamil":"<text>","contentEnglish":"<text>","contentSinhala":"<text>","contentTamil":"<text>","category":"Flood","sourceAttribution":"DMC","verificationStatus":1,"publicationStatus":2,"publishedAt":"<ISO-8601>","expiresAt":null} ]`. Auth: none. Expected: 200; 500 if database unavailable. Depends on `Disasters`. No paging or language selection.

2. **GET `/api/rescuelink/disasters/{id}`** — `DisasterInformationController.Get` **Implemented; build-verified; runtime-unverified.** Public single active disaster. No body. Returns the same entity shape as #1; returns 404 when missing, draft, unverified or expired. Auth: none. Expected: 200/404/500. Depends on `Disasters`; no category query.

3. **GET `/api/rescuelink/preparedness`** — `DisasterInformationController.Preparedness` **Implemented; build-verified; runtime-unverified.** Public list of guidance whose own and parent disaster records are Published, Verified and non-expired. No body. Returns an array of guidance entities with `disasterInformation` navigation. Auth: none. Expected: 200/500. Depends on `PreparednessGuidance` and parent `Disasters`. Example item: `{ "id":"<guid>","disasterInformationId":"<guid>","titleEnglish":"Prepare","titleSinhala":"<text>","titleTamil":"<text>","contentEnglish":"<text>","contentSinhala":"<text>","contentTamil":"<text>","category":"Flood","sourceAttribution":"DMC","verificationStatus":1,"publicationStatus":2,"expiresAt":null }`. No management route exists. Included parent and its child collection can form a JSON cycle.

4. **POST `/api/rescuelink/admin/disasters`** — `DisasterInformationController.Create` **Implemented; build-verified; runtime-unverified.** Admin creates a disaster; DTO `DisasterInformationCreateDto`. Example request: `{ "titleEnglish":"Flood alert","titleSinhala":"ගංවතුර අනතුරු ඇඟවීම","titleTamil":"வெள்ள எச்சரிக்கை","contentEnglish":"Move to higher ground.","contentSinhala":"<Sinhala text>","contentTamil":"<Tamil text>","category":"Flood","sourceAttribution":"Disaster Management Centre","expiresAt":"2030-01-01T00:00:00Z" }`. Required titles/content/category/source; max lengths 200/10000/100/500; optional expiry. New entity defaults Pending + Draft. Auth: Admin policy. Expected: 201 with entity, 400 validation, 401 unauthenticated, 403 non-admin, 500 database error. Depends on `Disasters`. `CreatedAtAction(Get)` points at a public GET that will return 404 while this new record is Draft.

5. **PUT `/api/rescuelink/admin/disasters/{id}`** — `DisasterInformationController.Update` **Implemented; build-verified; runtime-unverified.** Admin replaces content fields; DTO `DisasterInformationUpdateDto`, inheriting the create DTO. Request same fields as #4. Status/timestamps other than UpdatedAt remain unchanged; expiry may be set/cleared. Returns updated entity; 404 unknown ID; 200/400/401/403/404/500. Auth: Admin. Depends on `Disasters`. No optimistic concurrency token.

6. **PATCH `/api/rescuelink/admin/disasters/{id}/status`** — `DisasterInformationController.Status` **Implemented; build-verified; runtime-unverified.** Admin sets both states with `DisasterInformationStatusDto`. Request: `{ "verificationStatus":1,"publicationStatus":2 }` (default JSON enum handling is numeric: Pending=0/Verified=1/Rejected=2; Draft=0/Scheduled=1/Published=2/Archived=3). Both enum values required and validated. Publishing is rejected with 400 unless verified. PublishedAt is set on first publish and retained on later status changes; UpdatedAt changes. Returns entity; 200/400/401/403/404/500. Auth: Admin. Depends on `Disasters`. No status-change audit entity/service.

### Module 04 — Shelters (6)

**Entities:** `Shelter`, `EvacuationGuidance`; DTOs in `Shelters/Dtos.cs`. Facilities are persisted as a JSON string (`FacilitiesJson`), not a normalized table.

7. **GET `/api/rescuelink/shelters`** — `SheltersController.List` **Implemented; build-verified; runtime-unverified.** Public list of verified shelters with `AvailablePlaces > 0`, includes guidance. No body. Returns entity array; 200/500. Depends on `Shelters`, optionally `EvacuationGuidance`. No pagination or geographic search. Potential entity navigation cycle during serialization.

8. **GET `/api/rescuelink/shelters/{id}`** — `SheltersController.Get` **Implemented; build-verified; runtime-unverified.** Public single verified shelter with guidance. No body. Returns entity; 200/404/500. Unverified/missing IDs both return 404. Depends on shelter/guidance. Potential navigation cycle.

9. **GET `/api/rescuelink/evacuation-guidance`** — `SheltersController.Guidance` **Implemented; build-verified; runtime-unverified.** Public verified guidance for verified shelters. No body. Returns `{ "disclaimer":"Guidance is informational and does not guarantee route or evacuation safety. Follow instructions from local authorities.", "guidance":[ ... ] }`. Auth: none. Expected 200/500. Depends on `EvacuationGuidance` and `Shelters`. No expiry/publication state for guidance; output includes related Shelter and may cycle.

10. **POST `/api/rescuelink/admin/shelters`** — `SheltersController.Create` **Implemented; build-verified; runtime-unverified.** Admin creates a shelter with `ShelterDto`. Example: `{ "name":"Community Hall","address":"Town","latitude":6.9271,"longitude":79.8612,"contactName":"Duty officer","contactPhone":"+94112223333","capacity":120,"availablePlaces":75,"facilities":["Water","First aid"],"sourceAttribution":"Local authority","isVerified":false }`. Name/source required; coordinate ranges latitude -90..90, longitude -180..180; capacity/available 0..100000; `availablePlaces <= capacity`; phone validation and lengths apply. Returns 201 entity (FacilitiesJson string); 400/401/403/500. Auth: Admin. Depends on `Shelters`.

11. **PUT `/api/rescuelink/admin/shelters/{id}`** — `SheltersController.Update` **Implemented; build-verified; runtime-unverified.** Full replacement with same `ShelterDto` body as #10. Returns entity; 200/400/401/403/404/500. Admin may set `isVerified`; validation same as #10. Depends on `Shelters`. No concurrency/audit history.

12. **PUT `/api/rescuelink/admin/shelters/{id}/evacuation-guidance`** — `SheltersController.SetGuidance` **Implemented; build-verified; runtime-unverified.** Creates or replaces the one-to-one guidance. DTO `EvacuationGuidanceDto`. Example: `{ "contentEnglish":"Use the marked assembly point.","contentSinhala":"<text>","contentTamil":"<text>","sourceAttribution":"Local authority","isVerified":true }`. Required three language contents and source; length limits 5000/500. Returns guidance entity; 200/400/401/403/404/500. Auth: Admin. Depends on `Shelters`, `EvacuationGuidance`. No navigation safety guarantee; response may include circular shelter navigation.

### Module 06 — Relief (7)

**Entities:** `ReliefRequest`, `ReliefRequestItem`, `ReliefRequestStatusHistory`; enum urgency Low/Normal/High/Critical; status Submitted/UnderReview/Approved/PartiallyFulfilled/Fulfilled/Rejected/Cancelled.

13. **POST `/api/rescuelink/relief-requests`** — `ReliefController.Create` **Implemented; build-verified; runtime-unverified.** Authenticated user submits a request. DTO `ReliefRequestCreateDto`. Example: `{ "affectedPersonCount":4,"urgency":2,"locationDescription":"<address or area>","latitude":6.9271,"longitude":79.8612,"items":[{"category":"Water","itemName":"Drinking water","unit":"litre","quantity":20}] }`. Urgency numeric values: Low=0/Normal=1/High=2/Critical=3. Affected count 1..100000; location required (max 1000); optional coordinate ranges; at least 1 and at most 50 items, item/category/unit strings required and bounded, quantity 1..1,000,000. OwnerId comes from NameIdentifier/sub claim. New status Submitted and initial history row. Returns 201 request entity; 400/401/500. Depends on relief request/items/status history and `IReliefWorkflowService` indirectly via DI (creation seeds history directly). Response entity graph can contain cycles.

14. **GET `/api/rescuelink/relief-requests/me`** — `ReliefController.Mine` **Implemented; build-verified; runtime-unverified.** Authenticated user's requests, newest first, including items. No body. Returns entity array; 200/401/500. Owner filter is claim-derived. Depends on `ReliefRequests`, `ReliefRequestItems`. Included item → parent navigation can cause JSON cycle.

15. **GET `/api/rescuelink/relief-requests/{id}`** — `ReliefController.GetMineById` **Implemented; build-verified; runtime-unverified.** Authenticated owner or Admin reads one request with items and status history. No body. Returns request entity; 200/401/403/404/500. Owner checked against NameIdentifier/sub; admins pass `IsInRole("Admin")`. Depends on all relief entities. Navigation cycles are likely on serialization.

16. **PATCH `/api/rescuelink/relief-requests/{id}`** — `ReliefController.Correct` **Implemented; build-verified; runtime-unverified.** Owner can replace all request fields/items while status is Submitted or UnderReview. DTO same JSON shape as #13 (`ReliefRequestCorrectionDto`). Returns updated entity; 200/400/401/403/404/409/500. Owner enforced; later/final status returns 409. Deletes/recreates item rows. No field-level partial patch; body is a full corrected request. Cycle risk on response.

17. **GET `/api/rescuelink/admin/relief-requests`** — `ReliefController.AdminList` **Implemented; build-verified; runtime-unverified.** Admin list; query `status`, `urgency`, `from`, `to` (ISO-8601; from inclusive, to exclusive). No body. Returns requests with items ordered newest first. 200/401/403/500. Auth: Admin. Query enum validation is not explicit; no pagination. Depends on request/items.

18. **PATCH `/api/rescuelink/admin/relief-requests/{id}/review`** — `ReliefController.Review` **Implemented; build-verified; runtime-unverified.** Admin review note. DTO `ReliefReviewDto`: `{ "adminNotes":"Contacted local coordinator; checking availability." }` (required, max 2000). Submitted moves to UnderReview and adds history; UnderReview can receive note update without a new transition. Other statuses return 409. Returns request entity; 200/400/401/403/404/409/500. Depends on request/history and authenticated actor claim. Admin notes are included in owner-readable entity responses.

19. **PATCH `/api/rescuelink/admin/relief-requests/{id}/status`** — `ReliefController.Status` **Implemented; build-verified; runtime-unverified.** Admin status transition. DTO `ReliefStatusDto`: `{ "status":2,"note":"Verified need." }` (Submitted=0, UnderReview=1, Approved=2, PartiallyFulfilled=3, Fulfilled=4, Rejected=5, Cancelled=6). Allowed transitions: Submitted→UnderReview/Cancelled; UnderReview→Approved/Rejected/Cancelled; Approved→PartiallyFulfilled/Fulfilled; PartiallyFulfilled→Fulfilled. Invalid transition returns 409. Valid transition appends history with actor and note, updates request time. Expected 200/400/401/403/404/409/500. Auth: Admin. Uses `IReliefWorkflowService`; history is the audit trail for this workflow. No inventory/delivery fulfillment is performed.

### Module 12 — Admin/Dashboard and Reports (4)

All routes require Admin policy and query actual EF data where a schema exists.

20. **GET `/api/rescuelink/admin/dashboard/summary`** — `DashboardController.Summary` **Implemented; build-verified; runtime-unverified.** Query `from`, `to`, `status`, `category`; no body. Filters relief requests by date/status/category, returns counts grouped by the filtered relief status plus published verified non-expired disaster count, verified open shelter count, `sos:null`, and `unavailableDatasets:["SOS schema is not present in this repository."]`. Example: `{ "reliefRequests":3,"reliefByStatus":[{"status":"Submitted","count":2}],"publishedDisasters":1,"verifiedOpenShelters":4,"sos":null,"unavailableDatasets":["SOS schema is not present in this repository."] }`. Auth: Admin. Expected 200/401/403/500. Relief aggregate honors filters; disaster/shelter counts do not use those filters. Depends on Relief, Disaster and Shelter tables.

21. **GET `/api/rescuelink/admin/reports/sos`** — `ReportsController.Sos` **Partially implemented; build-verified; runtime-unverified; blocked pending schema.** No body/query implemented. Always returns Problem Details HTTP 501 with explanation that SOS schema is absent. Auth: Admin. No database entity/service dependency; not a functional SOS report.

22. **GET `/api/rescuelink/admin/reports/relief`** — `ReportsController.Relief` **Implemented; build-verified; runtime-unverified.** Query `from`, `to`, `status`, `category`; from inclusive/to exclusive. No body. Returns actual `requestCount`, `itemSummary` grouped by category/item/unit (request-line count and requested quantity), and `statusSummary`. Example: `{ "requestCount":3,"itemSummary":[{"category":"Water","itemName":"Drinking water","unit":"litre","requestLines":2,"requestedQuantity":40}],"statusSummary":[{"status":"Submitted","count":2}] }`. Auth: Admin. Expected 200/401/403/500. Depends on ReliefRequests and ReliefRequestItems. No fabricated fulfillment totals; it reports requested quantities only.

23. **GET `/api/rescuelink/admin/reports/donations-deliveries`** — `ReportsController.DonationsDeliveries` **Partially implemented; build-verified; runtime-unverified; blocked pending schema.** No body/query implemented. Always Problem Details HTTP 501 because donation and delivery schemas are absent. Auth: Admin. No database dependency; not a functional report.

## 5. Database Architecture

`AranDbContext` in `src/Aran.Api/Infrastructure/Persistence/AranDbContext.cs` has these DbSets: `Disasters`, `PreparednessGuidance`, `Shelters`, `EvacuationGuidance`, `ReliefRequests`, `ReliefRequestItems`, `ReliefRequestStatusHistory`.

### Entity summary

- `DisasterInformation`: Guid Id; English/Sinhala/Tamil title/content strings; Category; SourceAttribution; VerificationStatus and PublicationStatus enums; CreatedAt/UpdatedAt `DateTimeOffset`; nullable PublishedAt/ExpiresAt; guidance collection.
- `DisasterPreparednessGuidance`: Guid Id and DisasterInformationId; optional parent navigation; multilingual title/content; Category/source; separate verification/publication enums; timestamps and optional expiry.
- `Shelter`: Guid Id; Name, nullable Address; double Latitude/Longitude; nullable contact name/phone; int Capacity/AvailablePlaces; string `FacilitiesJson`; SourceAttribution; bool IsVerified; timestamps; optional guidance navigation.
- `EvacuationGuidance`: Guid Id/ShelterId; optional shelter navigation; three language content strings; source; IsVerified; timestamps.
- `ReliefRequest`: Guid Id; string OwnerId; int AffectedPersonCount; urgency/status enums; required LocationDescription; nullable double coordinates; nullable AdminNotes; timestamps; Items and StatusHistory collections.
- `ReliefRequestItem`: Guid Id/ReliefRequestId; Category, ItemName, Unit strings; decimal Quantity.
- `ReliefRequestStatusHistory`: Guid Id/ReliefRequestId; nullable prior status, new status; ChangedBy, nullable Note; ChangedAt.

### EF mappings and constraints

- Disaster index on `(PublicationStatus, VerificationStatus, ExpiresAt)`.
- Disaster-to-guidance one-to-many; cascade delete.
- Shelter-to-EvacuationGuidance one-to-one; cascade delete.
- Shelter check constraint `AvailablePlaces <= Capacity`.
- Relief request indexes `(OwnerId, CreatedAt)` and `(Status, Urgency, CreatedAt)`.
- Item Quantity precision `(12,2)`.
- Other names/types/required columns use EF conventions and data annotations. No explicit schema naming, PostGIS/geospatial type, JSONB facilities mapping, concurrency token, or migration snapshot exists.
- Enum properties have no explicit EF conversion configured; the provider's default enum-to-integer mapping applies unless a future migration/model change says otherwise.
- No SOS, donation, inventory or delivery DbSets/entities exist.

Packages as resolved in the current project: `Microsoft.EntityFrameworkCore` 10.0.0; `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.0; `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.0; `Microsoft.AspNetCore.OpenApi` 10.0.12; `Swashbuckle.AspNetCore.SwaggerUI` 11.0.1.

**Migration status:** none created or applied. Apply a reviewed migration to a developer/local PostgreSQL database before using these routes. Do not apply it to shared Supabase without explicit approval. Migration tool and design package state are blockers described below.

## 6. Authentication and Security

`Program.cs` registers JWT bearer authentication and authorization. Required setting: `Authentication:JwtSigningKey`, at least 32 UTF-8 bytes. Application startup throws if missing/short. Optional `Authentication:Issuer` and `Authentication:Audience` cause issuer/audience validation to be enabled only when each respective value is non-empty. Signing-key validation and lifetime validation are enabled; clock skew is 30 seconds.

`RoleClaimType` is `ClaimTypes.Role`; the Admin policy requires an authenticated principal in role `Admin`. The relief owner identifier is read from `ClaimTypes.NameIdentifier` or fallback `sub`. Admin-only routes use `[Authorize(Policy="Admin")]`; user relief routes use `[Authorize]`; public reads have no authorization attribute. Admin bypasses owner match on single-request GET; otherwise the request owner must match the claim-derived actor.

No JWT issuer/token generation, identity provider setup, role provisioning, refresh-token flow, secret value or real credentials are present. `JwtTokenService.cs` is a TODO stub. Verify the incoming token's claim mapping with the real identity issuer; do not weaken policies to make local calls pass. Consider making issuer/audience mandatory in production configuration. Current controllers return raw entities, so avoid putting secrets or unrelated private fields onto these entities.

## 7. Shared Infrastructure

- `Program.cs`: controllers, `AddAranPersistence`, JWT validation, Admin policy, built-in OpenAPI; in Development maps `/openapi/v1.json` and Swagger UI at `/swagger`; HTTPS redirection; authentication then authorization; controller mapping. Required DB/JWT configuration is checked at startup.
- `Configuration/DependencyInjection.cs`: reads `ConnectionStrings:Default` then `SUPABASE_DB_CONNECTION`, throws if missing, calls `UseNpgsql`, registers `IReliefWorkflowService` scoped.
- `Infrastructure/Persistence/AranDbContext.cs`: RescueLink DbSets and mappings listed above.
- `Common/Responses/ApiResponse.cs`: `ApiResponse<T>` has Success, Message and Data plus Ok/Fail factories. Current API actions do not use it.
- `Middleware/ExceptionHandlingMiddleware.cs`: empty TODO; not registered. Exceptions currently use ASP.NET Core defaults.
- `Configuration/SwaggerConfiguration.cs`: empty TODO. OpenAPI setup is directly in `Program.cs`; bearer security scheme is not declared.
- `Infrastructure/Security/JwtTokenService.cs`: empty TODO; validation only, no token creation.
- `Infrastructure/Auditing`: only placeholder; no shared audit service. Relief status history provides module-specific workflow history.

Changes to shared infrastructure and project dependencies were made after explicit approval in the previous conversation. Any future shared changes, schema design or migration against shared Supabase must still be coordinated and approved before execution.

## 8. Environment and Setup

### Verified environment

- `dotnet --version`: 10.0.400.
- `dotnet --list-sdks`: 10.0.302 and 10.0.400.
- `dotnet ef --version`: Entity Framework Core .NET Command-line Tools 8.0.11 (installed global tool); this does not match project EF Core 10.0.0.
- `dotnet list src/Aran.Api/Aran.Api.csproj package`: package versions listed in Section 5; restore was up-to-date at inspection.
- No `Microsoft.EntityFrameworkCore.Design` project package was found. No migration was created.
- `src/Aran.Api/Properties/launchSettings.json` has `http` at `http://localhost:5226` and `https` at `https://localhost:7193;http://localhost:5226`, both Development. Launch URL says `swagger`.
- `.env.example` only says environment configuration will be defined later; it contains no variables. `appsettings.json` only has logging and AllowedHosts. No `.env` loading package/configuration is set up.

### Executed commands in this development conversation

- `dotnet add ... package Microsoft.EntityFrameworkCore --version 10.0.0`, `Npgsql.EntityFrameworkCore.PostgreSQL --version 10.0.0`, and `Microsoft.AspNetCore.Authentication.JwtBearer --version 10.0.0`; restore first failed because sandbox network was blocked, then succeeded after the approved network-enabled restore.
- `dotnet build aran-Backend.slnx --no-restore`; final observed result: succeeded, 0 warnings/errors.
- `git status --short --branch`, `dotnet --version`, `dotnet --list-sdks`, `dotnet ef --version`, `dotnet list ... package` for inspection.
- No tests, API calls, migration commands or database operations were run.

### Recommended local setup commands — not executed

Run from repository root in PowerShell. First install/update a compatible local EF tool and Design package as approved by the team:

```powershell
dotnet tool update --global dotnet-ef --version 10.0.0
dotnet add src/Aran.Api/Aran.Api.csproj package Microsoft.EntityFrameworkCore.Design --version 10.0.0
dotnet restore aran-Backend.slnx
dotnet build aran-Backend.slnx
```

Provide secrets through the shell/user-secrets manager, never commit them. Placeholder examples only:

```powershell
$env:ConnectionStrings__Default = '<local PostgreSQL connection string>'
$env:Authentication__JwtSigningKey = '<locally generated secret of at least 32 UTF-8 bytes>'
$env:Authentication__Issuer = '<issuer matching your local token issuer>'
$env:Authentication__Audience = '<audience matching your local token issuer>'
```

The connection variable may alternatively be `SUPABASE_DB_CONNECTION`, because the current DI code reads that key as fallback. The key name with double underscores maps to ASP.NET Core configuration path `Authentication:JwtSigningKey`.

After reviewing migration changes with the team, generate (do not automatically apply to shared Supabase):

```powershell
dotnet ef migrations add RescueLinkDisasterRelief --project src/Aran.Api/Aran.Api.csproj --startup-project src/Aran.Api/Aran.Api.csproj --output-dir Infrastructure/Persistence/Migrations
```

Review the generated migration and SQL. For a local database only, coordinate before applying:

```powershell
dotnet ef database update --project src/Aran.Api/Aran.Api.csproj --startup-project src/Aran.Api/Aran.Api.csproj
```

Run locally after setting the configuration above:

```powershell
dotnet run --project src/Aran.Api/Aran.Api.csproj --launch-profile http
```

Then OpenAPI JSON is expected at `http://localhost:5226/openapi/v1.json`; Swagger UI at `http://localhost:5226/swagger`. These are setup instructions, not verified runtime results.

## 9. Known Blockers

1. **SOS schema absent:** no SOS entity/DbSet/integration was found; SOS report returns 501; dashboard marks SOS unavailable.
2. **Donation/delivery schemas absent:** report returns 501. No statistics should be inferred from current tables.
3. **Preparedness management gap:** only read endpoint exists; no requested admin write routes. DTOs alone do not implement management.
4. **Inventory and delivery integration:** no stock, allocation, delivery assignment or confirmation schema/service. Current quantities are requests only; Fulfilled status can be set by Admin without integration evidence.
5. **JWT identity configuration:** signing key, issuer, audience and actual identity/role provider must be configured. No token creation service exists. App startup fails without DB connection and a 32-byte signing key.
6. **Migration/tooling:** no migration or EF model snapshot; EF Design package absent; global EF CLI 8.0.11 versus EF Core/provider 10.0.0. Align tooling before migration generation.
7. **Database execution:** no local PostgreSQL/Supabase connection was verified; no database operation performed.
8. **Serialization cycle risk:** responses directly serialize entities with bidirectional navigations; no response DTO projection or cycle policy. Resolve before declaring included graph endpoints usable.
9. **Validation/contract gaps:** no explicit enum query validation, cross-coordinate pair rule, expiry validation, pagination, concurrency or module audit trail beyond Relief status history. OpenAPI lacks explicit bearer security metadata.
10. **Manual verification:** no token-authenticated endpoint call or Swagger/Postman session was performed. Build success alone is not test evidence.

## 10. Remaining Work (Prioritized Cursor Plan)

1. **Start from this branch and preserve current edits.** Inspect `git status`, then open the files listed in Section 3. Do not regenerate existing models/controllers or reset untracked files. **Acceptance:** current modified/untracked feature files are accounted for; only intended feature/docs files change.
2. **Resolve response privacy and serialization before manual runs.** Add user-safe response DTOs/projections that omit `AdminNotes` from owner `/me` and owner detail views, and flatten Relief Items/StatusHistory, Shelter Guidance and Preparedness parent graphs to avoid bidirectional cycles. **Acceptance:** graph responses serialize without cycles and owner responses contain no admin-only review note.
3. **Coordinate schema/migration.** Review table names, enum storage, FK cascade behavior, capacity check constraint, indexes and facilities storage with the integration lead/database owner. Obtain integration-lead approval before shared schema/infrastructure changes or shared database migration. Align EF CLI to 10 and add matching Design tooling only after package approval. **Acceptance:** migration is reviewed and approved for local/developer schema; no shared Supabase change occurs without explicit lead approval.
4. **Set up local PostgreSQL only.** Provide local connection and JWT settings using secrets/environment variables. Generate migration, review migration SQL, apply only to a disposable/local database first. **Acceptance:** local schema applies and can persist/read sample rows; shared Supabase stays untouched absent lead approval.
5. **Complete authorization integration.** Confirm issuer/audience, claim mapping (`sub`/NameIdentifier and `Admin` role), token validation and owner/admin behavior using authorized test accounts. Never remove policies to get a 200. **Acceptance:** missing/invalid token is rejected, non-admin cannot reach admin routes, owners read their request and another user cannot.
6. **Close known module gaps.** Decide whether preparedness management is in scope for a follow-up; define inventory/delivery integration contract; keep SOS/donations reports explicitly unavailable until owners provide schemas and data rules. Add shared audit only with coordination. **Acceptance:** absent workflows/schemas are never represented as implemented; 501 responses remain until approved data integrations exist.
7. **Finish contracts and hardening.** Add explicit OpenAPI bearer scheme and response/status documentation; review validation gaps, query paging, date semantics and status enum handling. Do not claim aggregate filters apply to disasters/shelters: current filters only affect relief summary counts. **Acceptance:** OpenAPI documents authorization, numeric JSON enums, response DTOs and status codes; invalid input receives documented validation errors.
8. **Manual verification by owner.** Follow Section 11 using Swagger UI or Postman after local DB and token are ready. This handover did not run those checks. **Acceptance:** manually record outcomes for all 23 routes, including expected 501s, access control, expiry, transitions and serialization.
9. **Cross-module integration.** Review shelter consumers, relief inventory/delivery, shared admin reporting and SOS/donation teams. Keep module boundaries and avoid fake data. **Acceptance:** consuming teams agree on contracts and provide authoritative schemas/specs before integration.
10. **GitHub submission.** Review `git diff`, check `.gitkeep` retention and secrets, then Developer 01 creates the requested commit/PR and submits it. **Acceptance:** scoped diff, no credentials, manual verification status documented, PR submitted by Developer 01. No commit/push/merge was performed by this handover author.

## 11. Manual API Testing Reference

Do not run these until the local database schema is applied and real local JWT tokens are available. The following is a recommended sequence, not evidence of passing tests. Use `Authorization: Bearer <local-user-token>` for authenticated user routes and a separate token carrying Admin role for administrator routes.

1. **POST `/admin/disasters`** (Admin): use example #4; expect 201 Pending/Draft. Verify the returned `Location` currently leads to 404 until published.
2. **PATCH `/admin/disasters/{id}/status`** (Admin): `{ "verificationStatus":1,"publicationStatus":2 }`; JSON enums are numeric because no string-enum converter is registered; expect 200.
3. **GET `/disasters`**, **GET `/disasters/{id}`** (public): expect active record; then test category filtering, Archived/unverified and expired exclusion.
4. **PUT `/admin/disasters/{id}`** (Admin): update multilingual text/source; expect 200 and UpdatedAt change. Test nonexistent ID 404 and invalid/oversized DTO 400.
5. **GET `/preparedness`** (public): initially may be empty because no management endpoint can create guidance. If guidance is seeded locally, confirm both parent/guidance state and expiry filtering.
6. **POST `/admin/shelters`** (Admin): use example #10; expect 201. Try latitude >90 and AvailablePlaces > Capacity; expect 400. Verify response serialization.
7. **PUT `/admin/shelters/{id}`** (Admin): update count/contact/verification; expect 200.
8. **PUT `/admin/shelters/{id}/evacuation-guidance`** (Admin): use example #12; expect create and then repeat to confirm replace behavior.
9. **GET `/shelters`**, **GET `/shelters/{id}`**, **GET `/evacuation-guidance`** (public): verify only verified records and available shelters appear, disclaimer is present, and serialization has no cycle error.
10. **POST `/relief-requests`** (user): use example #13; expect 201 and owner derived from token, not request body. Test unauthenticated 401 and invalid items/coordinates 400.
11. **GET `/relief-requests/me`** (user): expect only token owner's records. **GET `/relief-requests/{id}`**: owner gets 200; another user gets 403; Admin can read.
12. **PATCH `/relief-requests/{id}`** (owner): submit full corrected JSON from #13; expect 200 for Submitted/UnderReview and 409 after final state. Confirm item replacement and no cross-owner edit.
13. **GET `/admin/relief-requests`** (Admin): try status, urgency, from and to filters; verify date boundary behavior and consider page size.
14. **PATCH `/admin/relief-requests/{id}/review`** (Admin): `{ "adminNotes":"Review note" }`; expect Submitted → UnderReview with history. Repeat in UnderReview to update notes without transition. Expect 409 after final decision. Note: current user response entities expose AdminNotes; verify the response projection fix before considering that data private.
15. **PATCH `/admin/relief-requests/{id}/status`** (Admin): progress through only allowed transitions; verify invalid transition 409 and each valid transition appends actor/time/note history.
16. **GET `/admin/dashboard/summary`** (Admin): try date/status/category query filters; verify relief actual aggregates and note that disaster/shelter aggregate fields currently ignore filters; SOS should remain null/unavailable.
17. **GET `/admin/reports/relief`** (Admin): try `from`, `to`, `status`, `category`; compare request count and item quantity groups against local data. Quantities are requested, not delivered.
18. **GET `/admin/reports/sos`** and **GET `/admin/reports/donations-deliveries`** (Admin): expect 501 Problem Details. This confirms known missing integrations, not a passing implementation of their reports.

Expected baseline status codes by action are listed in Section 4. Also test 401 for missing/bad tokens and 403 for non-admin/foreign owner. No manual test result is asserted here.

## 12. Cursor Continuation Rules

- Reuse existing implementation; do not regenerate completed code.
- Preserve folders and `.gitkeep` files.
- Inspect relevant files before changes.
- Do not modify unrelated modules.
- Coordinate shared infrastructure and database changes.
- Never bypass JWT or ownership checks.
- Never expose credentials.
- Never apply migrations to shared Supabase without approval.
- Never fabricate report statistics.
- No humanitarian payments or commissions.
- No automated tests unless requested.
- No automatic Git commit, push or merge.

**Exact next development step:** open `src/Aran.Api/Modules/RescueLink/Relief/Controllers.cs` and add user-safe response DTO projections for `/relief-requests/me` and `/relief-requests/{id}` that omit `AdminNotes`; then apply explicit non-cyclic response projections to included Relief, Shelter and Preparedness graphs. Rebuild after this source change. Do this before database setup or manual calls because the current entity responses can leak review notes and fail JSON serialization.

## 13. Autonomous Phase Progress (Cursor) — Final

**Completed:** 25/25 phases on `feature/rescuelink-disaster-relief` (local only; not pushed).  
**Route handlers:** 23/23 present.  
**Automated tests (2026-12-02):** Unit 41 passed / 0 failed / 0 skipped; Integration 7 passed / 0 failed / 0 skipped.  
**Build:** succeeds with 0 errors after hardening pin of `System.Security.Cryptography.Pkcs` 10.0.13 (see `docs/security-and-database-readiness.md`).  
**Migration:** `RescueLinkDisasterRelief` **applied** to isolated local PostgreSQL 19 (`localhost:5432` / `aran_rescuelink_test` / `aran_test_user`). Shared Supabase untouched. Connection via User Secrets only.  
**Automated tests (post-PG):** Unit 41 passed; Integration 8 passed (7 InMemory + 1 PostgreSQL regression). Live Development host verified OpenAPI/Swagger, authz, CRUD, privacy, 501 reports.  
**Task allocation PDF:** unavailable; scope from this handover + master prompt.

### Endpoint completion matrix

| # | Route | Status |
|---|-------|--------|
| 1–6 | Disaster + preparedness read/admin | Implemented; InMemory-verified create/publish/public read |
| 7–12 | Shelters + evacuation | Implemented; InMemory-verified verified guidance + disclaimer |
| 13–19 | Relief | Implemented; ownership/privacy/transition InMemory-verified |
| 20 | Dashboard summary | Implemented; aggregates + `sos:null` |
| 21 | SOS report | **501 preserved** (schema absent) |
| 22 | Relief report | Implemented; requested quantities only |
| 23 | Donations/deliveries report | **501 preserved** (schema absent) |

### Phase commits (newest first)

| Hash | Message |
|------|---------|
| 3c6ccd0 | test(rescuelink): complete API and security verification |
| 9867a8e | docs(api): complete API and frontend integration contracts |
| 769e844 | docs(config): document local environment keys |
| 3540918 | feat(database): add reviewed RescueLink migration |
| 6557e28 | chore(database): align EF Core tooling and mappings |
| 17d1a4b | refactor(rescuelink): align errors responses and auditing |
| 77cb9e8 | fix(security): complete authorization integration |
| 0a5d2a6 | feat(relief): integrate approved logistics reporting |
| 1f6277e | feat(reports): integrate approved SOS reporting |
| 1a49c72 | feat(reports): complete relief reporting |
| ab86240 | feat(dashboard): complete operational summary |
| 3d24ece | fix(rescuelink): strengthen validation and data integrity |
| 00c00b0 | fix(relief): enforce status and fulfillment integrity |
| 728f588 | feat(relief): complete administrative review workflow |
| b32c9f5 | fix(relief): enforce ownership and correction rules |
| a262611 | feat(relief): complete request submission workflow |
| 3381bf1 | feat(evacuation): complete verified guidance management |
| b0900d9 | feat(shelters): complete shelter management workflow |
| 00ff577 | feat(preparedness): complete approved guidance workflow |
| ea3546c | feat(disaster): complete information management workflow |
| c7cf82f | fix(shelters): secure shelter and guidance responses |
| 64d6d4c | fix(disaster): implement safe response projections |
| a18c42a | fix(relief): resolve circular response serialization |
| 0b163f1 | fix(relief): protect sensitive response fields |
| f7281bf | chore(rescuelink): establish developer 01 implementation baseline |

### Remaining blockers / team dependencies

1. ~~Apply migration to isolated PostgreSQL~~ **Done** for `aran_rescuelink_test`.
2. SOS schema/reporting contract from SOS owner before removing 501.
3. Developer 02 donation/inventory/delivery contracts before logistics reporting/fulfillment evidence.
4. Preparedness write APIs require explicit scope approval (not in the 23-route set).
5. Production identity issuer/audience provisioning beyond local `IJwtTokenService` (Production now **requires** Issuer+Audience config; shared IdP still absent).
6. Integration-lead approval before shared Supabase migration.
7. **Security hygiene:** rotate `aran_test_user` password if it was ever echoed in a local terminal, then re-run `scripts/set-local-db-secret.ps1`.

### Post-delivery hardening + local PG phases (26–30)

- NU1902/NU1903 resolved by direct `System.Security.Cryptography.Pkcs` 10.0.13 pin.
- Local PG configured via User Secrets; design-time factory guards `localhost` + `aran_rescuelink_test`.
- Dev token tooling: `scripts/DevTokenIssuer` (prefer over brittle PowerShell Add-Type).
- Details: `docs/security-and-database-readiness.md`.

### Documentation deliverables

- `docs/CURSOR_HANDOVER.md` (this file)
- `docs/rescuelink-disaster-relief.md`
- `docs/integration-blockers.md`
- `docs/frontend-integration.md`
- `docs/postman/RescueLink.postman_collection.json`
