# RescueLink integration blockers (Developer 01)

## SOS reporting (`GET /api/rescuelink/admin/reports/sos`)

**Status:** HTTP 501 preserved.

**Dependency:** Responsible SOS developer must supply an approved schema and reporting contract (entities/DbSets or service interface). None are present in this repository.

**Privacy:** When integrated, omit sensitive victim identifiers and exact private locations from aggregate reports unless explicitly approved.

**Dashboard:** `sos` remains `null` with `unavailableDatasets` explaining the missing schema. Do not fabricate SOS totals.

## Donations / inventory / delivery (`GET /api/rescuelink/admin/reports/donations-deliveries`)

**Status:** HTTP 501 preserved.

**Dependency:** Developer 02 must supply approved donation, inventory allocation and delivery contracts. Current relief module only stores requested quantities and administrative status markers.

**Relief coordination rules once contracts exist:**

- Prevent duplicate stock allocation against the same request lines.
- Do not set delivered quantities from request quantities.
- Do not treat `Fulfilled` / `PartiallyFulfilled` as proof of logistics completion without delivery evidence.

## Preparedness write APIs

**Status:** Out of the assigned 23-route set. Blocked pending explicit scope approval before adding management endpoints.
