# RescueLink SOS backend handoff

## Implemented

- Registered mobile accounts and authenticated Guests can submit SOS requests. Authentication and role handling remain in the existing mobile/Guest services. SOS is quota-exempt through `GuestService.AcceptAsync`; no public quota endpoint was added.
- Requests support self/another person, optional category/description/contact details, GPS pair with accuracy/time, manual location/landmark, affected count, urgency, selected emergency contacts, and a durable client UUID. Missing location and optional fields are accepted.
- Same-owner retries with the same client UUID and canonical payload return the existing record. Conflicting reuse returns `409`. Unique owner/request indexes protect concurrent inserts. Initial history and existing audit log rows commit with the SOS record.
- Owners can list/read their own SOS requests and history. Admins can page/filter incoming requests, read detail, move human review status, and correct location with reason/actor/time provenance. Original submitted coordinates are preserved.
- Personal SMS targets are saved as per-request recipient snapshots, and the authenticated owner gets the targets in the SOS response. The receiver number is supplied only from `RescueLink__Sos__DemonstrationReceiver__PhoneNumber`; default is blank because no approved number was provided. No SMS is sent.
- Client SMS statuses are separate from server receipt and Admin review. The API records `ComposerOpened`, `SubmittedByDevice`, or `Failed` as client-reported. It does not support delivery confirmation, a gateway, dispatch, or rescue guarantees.

## Routes

| Method and route | Access | Behavior |
|---|---|---|
| `POST /api/rescuelink/sos` | Mobile Bearer or Guest | Persist SOS and initial history; registered new returns 201, Guest/replay returns 200 |
| `GET /api/rescuelink/sos` | Owner | Up to 100 latest owned requests |
| `GET /api/rescuelink/sos/{id}` | Owner | Owned detail; includes owner-only recipient numbers |
| `GET /api/rescuelink/sos/{id}/history` | Owner | Owned timeline |
| `PATCH /api/rescuelink/sos/{id}/communication-status` | Owner | Reports device SMS composer/submission/failure status |
| `GET /api/rescuelink/emergency-contacts` | Registered mobile | List own saved contacts |
| `POST /api/rescuelink/emergency-contacts` | Registered mobile | Add own contact; duplicate returns 409 |
| `PUT /api/rescuelink/emergency-contacts/{id}` | Registered mobile | Update own contact |
| `DELETE /api/rescuelink/emergency-contacts/{id}` | Registered mobile | Remove own contact |
| `GET /api/admin/sos?page=1&pageSize=25&status=AwaitingReview` | Admin | Filtered, paged incoming requests |
| `GET /api/admin/sos/{id}` | Admin | Detail/history; includes reporter and affected-person numbers but not saved recipient numbers |
| `PATCH /api/admin/sos/{id}/review` | Admin | Body `{ "status": "UnderReview", "note": "Human review started" }` |
| `PATCH /api/admin/sos/{id}/location` | Admin | Body `{ "latitude": 6.91, "longitude": 79.81, "reason": "Confirmed during call" }` |

Emergency contact body:

```json
{
  "name": "Maya",
  "phoneNumber": "0712345678",
  "relationship": "Family",
  "notifyOnSos": true
}
```

SOS body accepts `clientRequestId`, `isForSelf`, `affectedPersonName`, `emergencyCategory`, `description`, `reporterPhone`, `affectedPersonPhone`, `locationDescription`, `nearbyLandmark`, `latitude`, `longitude`, `locationAccuracyMeters`, `locationCapturedAtUtc`, `affectedPeopleCount`, `urgency`, and either `selectedEmergencyContactIds` (registered) or `guestContacts` (Guest). Optional values can be omitted. Affected-person name is required only for `isForSelf=false`; coordinates must be a complete pair.

Submit response fields: `id`, `clientRequestId`, `serverReceiptStatus`, `serverReceivedAtUtc`, `reviewStatus`, `personalSmsStatus`, `demonstrationReceiverStatus`, `demonstrationSmsStatus`, `receiverLabel`, optional `demonstrationReceiverNumber`, `personalSmsRecipients`, `compactSmsPayload`, and `replayed`. Server receipt becomes `Received` only after the request, history and audit row have saved successfully.

## Persistence and migration

Tables: `emergency_contacts` (FK to users), `sos_requests` (exactly one user/Guest owner), `sos_request_history` (immutable timeline), and `sos_alert_recipients` (request-level number/name snapshot with optional contact FK). Unique owner/client UUID indexes provide idempotency. RLS is enabled and direct Supabase client table privileges are revoked. Admin and owner scope is enforced by API authorization/query predicates.

The merged chain had 28 migrations through `20261202164325_AddGuestAndProviderIdentityPersistence`. Three new ordered migrations bring the chain to 31. See [pending SQL](../src/Aran.Api/Infrastructure/Persistence/Migrations/20261203214332_RescueLinkSos.Pending.sql) and its [review notes](../src/Aran.Api/Infrastructure/Persistence/Migrations/20261203214332_RescueLinkSos.Review.txt). SQL was generated offline and has not been applied. No historical migration, row, or shared database was modified.

Configure the demonstration receiver privately in the API process with `RescueLink__Sos__DemonstrationReceiver__PhoneNumber`. Its label defaults to “Olympus project demonstration receiver”. Do not commit the number to configuration files or send an SMS for verification.

## Manual Swagger checks

Run only against an isolated development database. The generated SQL must be reviewed and applied by the owner before API startup; this task did not apply it to any database.

1. Create a Guest session using `POST /api/guests/session`; use its token with `Authorization: Guest <token>` in Swagger or curl. Also test a registered mobile Bearer token.
2. Submit a minimal SOS with a new `clientRequestId` and no location. Confirm acknowledgement is `Received` and review status is `AwaitingReview`.
3. Repeat the exact body and UUID; confirm the same SOS `id` is returned. Change the description while retaining that UUID; confirm `409`.
4. Add/list/update/delete a synthetic emergency contact as one registered user. Repeat using a second user and verify no cross-user read/update/delete succeeds. Select the contact in an SOS and confirm only that owner receives its number.
5. Create three eligible Guest requests using the existing feature flows, then submit SOS. Confirm it succeeds and `/api/guests/usage` remains at three.
6. As non-Admin, confirm `/api/admin/sos` is forbidden. As Admin, list, inspect detail, review, and correct location. Confirm the original location remains and history records correction reason/provenance.
7. With no receiver config, confirm `NotConfigured`. If a synthetic demonstration receiver is later supplied in the API environment, confirm only the configured value is returned to the authenticated request owner. Do not send a message.
8. Report `ComposerOpened` and `SubmittedByDevice` with the owner communication-status endpoint only as status-contract checks; these do not send or confirm an SMS.

## Verification and limits

- API build: succeeded, 0 warnings/errors.
- Focused SOS unit/migration tests: 13 passed.
- Full unit suite: 745 passed, 0 failed, 0 skipped.
- In-memory HTTP integration suite excluding the PostgreSQL fixture: 10 passed, 0 failed, 0 skipped.
- PostgreSQL-backed integration tests were not run because their fixture reads developer User Secrets and could point at shared Supabase. No live PostgreSQL migration, Swagger session, mobile device SMS, Flutter tests, or Angular tests were run.
- Angular checkout and the brief's `aran_sos_emergency_screen.dart` path were not present in the shared project directory. See the separate [Flutter](FlutterSosDeveloperHandoff.md) and [Angular](AngularSosDeveloperHandoff.md) developer prompts.
