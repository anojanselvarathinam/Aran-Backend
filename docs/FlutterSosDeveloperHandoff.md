# Flutter SOS developer prompt

Implement the mobile side of the SOS backend contract below. Work only in `Aran-Flutter_Frontend`; do not change backend files for this handoff.

## Current Flutter files inspected

- `lib/modules/aran/home/widgets/sos_swipe_control.dart:10` — existing reusable swipe confirmation. Keep this confirmation and avoid adding a second countdown.
- `lib/modules/rescuelink/sos/screens/request_help_screen.dart:18` and `:193` — request form and current submit handler. It currently stores a local “Not sent” request and requires location and contact input.
- `lib/modules/rescuelink/sos/models/rescue_request_model.dart:9` — request model, including `transmissionStatus` and acknowledgement fields.
- `lib/modules/rescuelink/sos/repositories/rescue_request_repository.dart:9` — repository is currently in-memory only.
- `lib/modules/rescuelink/sos/screens/request_details_screen.dart:16` and `:355` — detail and transmission status UI.
- `lib/modules/rescuelink/sos/screens/request_submitted_screen.dart:7` — submitted-request UI.
- `lib/modules/rescuelink/home/screens/my_requests_screen.dart:10` and `:412` — request list and status badge.
- `lib/modules/rescuelink/home/screens/my_profile_screen.dart:10` — profile screen; no emergency-contact management screen was found in the inspected Flutter `lib` tree.
- `lib/modules/rescuelink/volunteers/screens/volunteer_emergency_sos_screen.dart:28` and `:269` — Volunteer SOS implementation.
- `lib/shared/widgets/global_sos_button.dart` — shared SOS affordance; use the current global flow for all RescueLink roles, including Donor and Volunteer.

The brief's `lib/modules/aran/home/screens/aran_sos_emergency_screen.dart` was not present in this Flutter checkout. No Angular checkout was present beside the backend and Flutter repositories. Donor-specific SOS control paths were not found; the global SOS control is the observed shared entry point.

## API contract

All routes use the configured API origin plus these paths. JSON field names are camelCase.

### SOS

- `POST /api/rescuelink/sos` — registered mobile access token (`Authorization: Bearer …`) or Guest token (`Authorization: Guest …`). New registered submission returns `201`; Guest submission and idempotent replay return `200`. A replay with the same owner and `clientRequestId` and same canonical payload returns the original request. Reusing the identifier with different data returns `409`.
- `GET /api/rescuelink/sos` — the current authenticated owner’s latest 100 SOS requests.
- `GET /api/rescuelink/sos/{id}` — owner-only detail, including the owner’s selected contact numbers and original/corrected location.
- `GET /api/rescuelink/sos/{id}/history` — owner-only status and correction history.
- `PATCH /api/rescuelink/sos/{id}/communication-status` — owner reports SMS composer or device submission state. Body: `{"target":"PersonalContacts","status":"ComposerOpened"}`. `target` is `PersonalContacts` or `DemonstrationReceiver`; `status` is `ComposerOpened`, `SubmittedByDevice`, or `Failed`. These are client-reported states. Delivery confirmation is not supported; do not label a composer opening or a device submission as delivery.

Example SOS body:

```json
{
  "clientRequestId": "b148f95b-e6c0-42a7-8fbb-5504ea5a36e4",
  "isForSelf": false,
  "affectedPersonName": "Person needing help",
  "emergencyCategory": "Medical",
  "description": "Needs assistance",
  "reporterPhone": "0712345678",
  "affectedPersonPhone": "0771234567",
  "locationDescription": "Town and road",
  "nearbyLandmark": "Near the school",
  "latitude": 6.9271,
  "longitude": 79.8612,
  "locationAccuracyMeters": 18.0,
  "locationCapturedAtUtc": "2026-12-04T10:00:00Z",
  "affectedPeopleCount": 1,
  "urgency": "High",
  "selectedEmergencyContactIds": ["c5fb1689-2178-4ca0-a6cf-c0290324c215"]
}
```

All optional fields may be omitted. Coordinates must be a valid pair; never fabricate coordinates or text location. `isForSelf=false` requires `affectedPersonName`. Use saved contact IDs for registered users; Guest requests may instead send `guestContacts: [{"name":"Contact","phoneNumber":"0712345678"}]`. Do not send both contact forms.

The submit response contains `id`, `clientRequestId`, `serverReceiptStatus`, `serverReceivedAtUtc`, `reviewStatus`, `personalSmsStatus`, `demonstrationReceiverStatus`, `demonstrationSmsStatus`, `receiverLabel`, optional `demonstrationReceiverNumber`, `personalSmsRecipients`, `compactSmsPayload`, and `replayed`. Treat `serverReceiptStatus: Received` as server acknowledgement only. The receiver label identifies the project demonstration receiver; it does not indicate rescue agency integration.

The server returns the selected personal recipient numbers only to the authenticated request owner. Use these and the configured demonstration number to prepare device SMS. Never log or expose the numbers. No SMS gateway exists and no backend SMS is sent.

### Emergency contacts

Registered mobile tokens only:

- `GET /api/rescuelink/emergency-contacts`
- `POST /api/rescuelink/emergency-contacts`
- `PUT /api/rescuelink/emergency-contacts/{id}`
- `DELETE /api/rescuelink/emergency-contacts/{id}`

Create/update body: `{"name":"Maya","phoneNumber":"0712345678","relationship":"Family","notifyOnSos":true}`. Numbers are normalized to international form; duplicate numbers for one account return `409`. Add contact management under Profile and let users opt contacts in/out of SOS.

## Integration work

1. Generate one UUID `clientRequestId` when the user confirms SOS. Persist the complete pending request locally before network or SMS work. Reuse that identifier and body on all retries, including after app restart.
2. Keep the existing swipe/confirmation control. SOS works for normal users, verified service providers, Donors, Volunteers, and authenticated Guests. Do not make SOS depend on registration, quota balance, location, phone, category, description, contacts, camera, or optional fields.
3. Use GPS permission only when location is requested. Preserve capture accuracy/time. If permission is denied or GPS is unavailable, accept the user's manual location or submit without location; do not infer a location. Keep reporter and affected-person location distinct.
4. On a server response, set server receipt to `Received` only after HTTP success; store the server `id` and acknowledgement timestamp. On timeout/offline, show `Not sent` and preserve the local request. Do not show `Received` because an SMS composer opened or an SMS API returned a submission result.
5. For device SMS, use the platform's supported SMS composer/API and required Android/iOS permission or entitlement flow. Use the response's compact payload online. Before any server acknowledgement, use the local client identifier and the available location only. Queue no false delivery confirmation. Report `ComposerOpened`, `SubmittedByDevice`, or `Failed` to the status endpoint when connected; the response labels them `ClientReported`.
6. Synchronize `GET /api/rescuelink/sos` into My Requests and use owner detail/history for refresh. Keep server receipt, personal SMS, demonstration receiver SMS, and Admin review as separate UI states.
7. Respect the Guest limit popup and registration navigation for exhausted eligible non-emergency features, using the existing shared Guest usage workflow. Never show that popup for SOS or public emergency information. Registration/Login should return to the same pending SOS after completion.
8. Add profile role switching using the existing shared account/profile workflow. Keep one account/token identity; do not add donor/volunteer login flows. Confirm the shared SOS button is visible in all mobile role shells.
9. The existing form supports a photo, but the backend contract has no image upload/storage endpoint. Keep photos local or defer upload until separately approved; do not include base64 or a public URL in the SOS request. Existing QR/verification UI likewise has no backend verification route; do not present its locally constructed link as server verification.

## Flutter verification

Add tests for offline persistence/restart and idempotent retry, no-location SOS, each account role, Guest after quota exhaustion, contact selection/privacy, SMS composer versus submission labels, denied location permission, and the registration popup only on restricted non-emergency features. Run the focused SOS/widget tests and the full Flutter test suite, and report pass/fail/skip counts.
