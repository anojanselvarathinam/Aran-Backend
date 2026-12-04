# Developer 02 — RescueLink Backend Handover

**Branch:** `feature/rescuelink-donation-logistics`
**Scope:** ARAN RescueLink LK Modules 07, 08, 10 and 11
**Status:** Ready for team-leader review; not production-ready. Migration approval is pending. All 23 routes are wired, but zero endpoints are active in production because all four controllers retain `[NonController]`.

## Scope and architecture

Developer 02 delivered Donation Management (Module 07), Relief Hub and Inventory Management (Module 08), Relief Delivery and Tracking (Module 10), and Request Credibility Screening (Module 11). The implementation uses ASP.NET Core Web API on .NET 10, C#, EF Core/Npgsql, PostgreSQL mappings, dependency injection, JWT-based authentication/authorization, xUnit, SQLite unit-test infrastructure, and an isolated ASP.NET Core integration-test host.

Each module is organized around request/response DTOs, domain entities, repository contracts and EF Core repositories, service contracts and services, and controllers. Controllers have `[NonController]`, so production MVC does not discover these unfinished-schema routes. The isolated integration test host opts them into discovery and uses in-memory storage and test-only substitutes.

## The 23 planned endpoints

“Wired” means a controller route calls the service. It does not mean that every route is enabled in production or that every external workflow is available.

| Module | Endpoint | Status |
|---|---|---|
| Donation | `POST /api/rescuelink/donations` | Implemented and tested; authenticated donor creation |
| Donation | `GET /api/rescuelink/donations/me` | Implemented and tested; authenticated donor list |
| Donation | `GET /api/rescuelink/donations/{id}` | Implemented and tested; authorized detail access |
| Donation | `PATCH /api/rescuelink/donations/{id}` | Implemented and tested; owner-only pending update/withdrawal |
| Donation | `GET /api/rescuelink/admin/donations` | Implemented and tested; SharedAdmin review list |
| Donation | `PATCH /api/rescuelink/admin/donations/{id}/review` | Implemented and tested; SharedAdmin acceptance/rejection |
| Inventory | `GET /api/rescuelink/hubs` | Implemented and tested; lists active hubs only; there is no optional status-filter parameter |
| Inventory | `POST /api/rescuelink/admin/hubs` | Implemented and tested; SharedAdmin hub creation |
| Inventory | `PUT /api/rescuelink/admin/hubs/{id}` | Implemented and tested; SharedAdmin full hub update |
| Inventory | `GET /api/rescuelink/admin/hubs/{id}/inventory` | Implemented and tested; SharedAdmin inventory retrieval |
| Inventory | `POST /api/rescuelink/admin/inventory/receipts` | Implemented and tested; authorized confirmed physical receipt |
| Inventory | `POST /api/rescuelink/admin/inventory/allocations` | Implemented and tested; requires verified approved request |
| Inventory | `POST /api/rescuelink/admin/inventory/transfers` | Implemented and tested; creates Pending transfer only; no stock movement |
| Delivery | `POST /api/rescuelink/admin/deliveries` | Partially functional; supported routes/actors work and unsupported assignee types fail closed |
| Delivery | `GET /api/rescuelink/deliveries/me` | Partially functional; donor-owned donor assignments work; volunteer listing fails closed without trusted eligibility |
| Delivery | `GET /api/rescuelink/deliveries/{id}` | Partially functional; admin and verified donor-owner access work; volunteer access fails closed |
| Delivery | `PATCH /api/rescuelink/deliveries/{id}/acceptance` | Partially functional; supported donor assignment checks work; unavailable actors fail closed |
| Delivery | `PATCH /api/rescuelink/deliveries/{id}/pickup` | Partially functional; requires accepted supported assignment and valid quantities |
| Delivery | `PATCH /api/rescuelink/deliveries/{id}/status` | Partially functional; only allowed transitions and supported actors work |
| Delivery | `POST /api/rescuelink/deliveries/{id}/confirmation` | Blocked; non-success until trusted receiver authorization and atomic inventory settlement exist |
| Screening | `POST /api/rescuelink/admin/screening/{requestId}/analyze` | Partially functional for relief requests with limited evidence; SOS analysis is blocked |
| Screening | `GET /api/rescuelink/admin/screening/flagged` | Implemented and tested; pending human review list |
| Screening | `PATCH /api/rescuelink/admin/screening/{id}/review` | Implemented and tested; human review decisions; no underlying request status change |

Current endpoint classification is 15 implemented and tested, 7 partially functional, and 1 blocked. This is code/test status, not production activation: zero endpoints are currently active in production.

All four controllers remain inactive in production through `[NonController]`. Test-host controller discovery is isolated to integration tests.

## Entities and persistence mapping

The 17 Donation, Hub/Inventory, Delivery, and Screening entities have EF Core configurations and `AranDbContext` DbSets. Mappings define keys, relationships, enum/check constraints, decimal precision, timestamp handling, operation-reference binary keys, and uniqueness constraints. Repositories use asynchronous EF Core operations, cancellation tokens, transactions, expected-state checks, and provider-specific conflict handling where applicable. Donation and inventory quantities and status histories are persisted with their owning aggregate operations; inventory transactions and screening reviews are append-only by repository behavior.

The mappings have **not** been migrated to a deployed PostgreSQL database. No migration or model snapshot was generated or changed as part of this work. In-memory and SQLite tests do not prove PostgreSQL locking, transaction isolation, binary uniqueness, timestamp precision, or constraint behavior.

## Security, privacy, and humanitarian safeguards

- Controllers use existing authorization policies, including `SharedAdmin` and `RescueLinkDonor`, and take actor identity from a single authenticated `sub` claim. Services also validate trusted identity/authorization context. Client-supplied actor IDs or roles are not trusted.
- Donation reads and writes enforce owner/admin boundaries. General responses omit private donor contact/location details, internal actor identities, and restricted review information.
- Hub and delivery responses omit restricted contact/location details and internal actors. Screening responses omit related request identifiers, reviewer identities, and private review reasons.
- Donation acceptance does not increase inventory. Inventory increases only on a physical receipt operation.
- Physical receipts validate donor/item relationships, eligible donation states, cumulative receipts, stock balances, and duplicate operation references. Allocation checks stock conservation and approved-request verification.
- A Pending inventory transfer does not reserve, deduct, or credit stock.
- Volunteer eligibility, hub-management authority, and receiving authority are not fabricated. Unsupported paths fail closed.
- Delivery reads fail closed for volunteer-only access while trusted volunteer eligibility is unavailable. A donor or dual-role account sees only delivery records tied to a persisted donor assignment and the matching persisted donation owner; the donor role alone does not grant access.
- Screening is rule-based and advisory, not a trained AI model. `NoFlagsDetected` is not proof of authenticity. Screening must not reject, suppress, or delay SOS processing, and never changes an underlying request's approval/status.
- **All humanitarian donations, inventory allocation, delivery, and screening operations remain free.** No payment, fee, or commission workflow is implemented.

## OperationReference-V1

Receipt and delivery-confirmation references use the shared `OperationReferenceNormalizer` contract: Unicode 16.0 White_Space trimming, Unicode simple case folding from pinned C/S mappings, strict UTF-8 canonical bytes, and PostgreSQL `bytea` equality. The trimmed original value is retained. Blank values, NUL, unpaired surrogates, and values over 128 UTF-16 code units are rejected. This intentionally replaces `OrdinalIgnoreCase` semantics. Receipts are globally unique by canonical key; delivery confirmations are unique by delivery/reference/item. Repository implementations must derive keys through the shared normalizer and protect aggregate-level duplicate checks transactionally.

## Build and test verification

Verified commands and results:

```powershell
dotnet build src/Aran.Api/Aran.Api.csproj --no-restore
dotnet build tests/Aran.UnitTests/Aran.UnitTests.csproj --no-restore
dotnet build tests/Aran.IntegrationTests/Aran.IntegrationTests.csproj --no-restore
dotnet build aran-Backend.slnx --no-restore -m:1
```

All four builds succeeded with zero warnings and errors. The default parallel solution build has failed in MSBuild project-reference target discovery without a compiler diagnostic; serial `-m:1` is the verified workaround. No solution configuration was changed.

Verified tests:

- Developer 02 unit tests: **225 passed** (combined targeted run after the final authorization correction).
- Developer 02 API tests: **26 passed** (combined isolated targeted run after the final authorization correction).
- Safe broader integration suite: **33 passed**. PostgreSQL-backed `RescueLinkPostgresApiTests` was excluded because its fixture reads user secrets and connects to PostgreSQL.
- Broader unit suite: **837 passed, 9 failed, 846 total**. Failures were existing migration/model/snapshot assertions: `AuthenticationModelTests`, `NearFixLifecycleMigrationTests`, `NearFixJobMigrationTests`, `ProviderServicesMigrationTests`, `ProviderAvailabilityMigrationTests`, `CommonBackendMigrationTests`, `ServiceCategoryTests`, `ProviderServiceCoverageMigrationTests`, and `NearFixBookingMigrationTests`. These are not Dev 02 focused-test failures. They were not “fixed” by changing migrations, snapshots, or historical assertions; migration approval remains pending.

The Testing integration factory selects `Testing`, removes production database registrations/hosted services, uses EF InMemory, and opts into these four controllers only for tests. The separate PostgreSQL integration fixture was not run. No production or shared database connection was made.

The production DI registration of `IRescueLinkTestTokenIssuer` is present in `HEAD` and is inherited shared code; it requires team review before any production activation. `DependencyInjection.cs` is UTF-16 LE both in `HEAD` and in the worktree, so no encoding correction is needed.

## Audit behavior

Services call the shared `IModuleAudit` abstraction. Domain status/history/transaction records are also written through their repositories. Before deployment, verify the configured audit sink's durable storage, access controls, retention, and transaction relationship to domain writes; an application audit call and append-only domain history are not automatically an independently durable security audit trail.

## Remaining blockers and deployment prerequisites

1. Team approval of entity mappings and a migration plan; generate/review migrations only after approval, then apply them through the approved deployment process.
2. PostgreSQL verification in an authorized isolated database: migration application, check/FK/unique constraints, `bytea` exact-key behavior, concurrent receipt/confirmation attempts, row/aggregate locks, transaction rollback, decimal precision, and timestamp precision.
3. Trusted volunteer eligibility and hub-management authorization providers.
4. Trusted receiving-actor authorization tied to destination type/ID, plus atomic delivery confirmation and inventory/transfer settlement. Until then, delivery receipt confirmation must remain blocked and must not claim stock settlement or completion.
5. Trusted SOS entity/provider and reliable screening evidence providers. SOS screening remains unavailable; relief-request screening currently has insufficient verified evidence for substantive inconsistency findings.
6. Verify durable audit sink behavior and operations/retention requirements.
7. Review and resolve the 9 broader migration/model test failures with the team as part of approved shared migration/snapshot work; do not hide them by weakening assertions.
8. Recheck default parallel solution-build behavior in the target CI environment; use serial build temporarily if accepted by the team.

## Recommended approval and release sequence

1. Team leader reviews the staged source/test diff and this handover; confirm all untracked files are intentional.
2. Approve entity mappings, migration contents, deployment order, rollback plan, and PostgreSQL validation environment.
3. Integrate trusted volunteer, hub-staff, receiving, SOS, and evidence providers without accepting client-supplied authority.
4. Implement and test delivery confirmation plus inventory settlement as one atomic workflow before enabling that operation.
5. Verify audit durability, privacy controls, concurrency behavior, and the full test suite in isolated approved infrastructure.
6. Apply approved migrations, run smoke/regression checks, and obtain explicit production activation approval.
7. Remove `[NonController]` only in a separately reviewed activation change after database schema and all required authorization/dependency checks are ready.

Until those steps are approved and completed, this work is for review and integration preparation only; it is not a production-readiness claim.
