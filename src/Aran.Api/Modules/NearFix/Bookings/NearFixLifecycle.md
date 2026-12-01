# NearFix booking and job lifecycle

## Booking requests

`POST /api/nearfix/bookings` and `PUT /api/nearfix/bookings/{id}` accept an optional `bookingType` of `Advance`, `SameDay`, or `Instant`. Scheduled requests still supply UTC `preferredAtUtc`; the server classifies an omitted type using the Asia/Colombo calendar date. `Instant` must be explicit and must omit `preferredAtUtc`; the server records an immediate UTC service time. Pending historical bookings are `Legacy` and require a customer edit before acceptance.

The customer reads `GET /api/nearfix/settings/transport-charge` before creating or editing a booking. If a rate is configured, the request must include its `transportRateConsentVersion`. A rate change before provider acceptance returns 409 and requires the customer to edit the pending booking with the new version. The accepted booking retains the agreed rate. Billing remains disabled pending an explicit consent step that binds an authorized road distance and amount; the existing rate-version consent alone does not authorize a calculated fee.

When routing is enabled, the assigned provider can retrieve a route with `GET /api/nearfix/jobs/{id}/navigation` after acceptance and during active job states. It uses the provider's saved location and booking service location. The response is private and uncached at the HTTP layer. A routing failure never supplies a distance fallback or changes a financial snapshot.

Provider acceptance stores the cancellation deadline and reminder time based on the server acceptance timestamp. Advance uses two hours and a 15 minute reminder; SameDay uses 30 minutes and a five minute reminder; Instant uses five minutes and a one minute reminder. Scheduled deadlines are capped at the agreed service time. Pending requests expire after 24 hours. Scheduled bookings cannot be accepted after service time.

`PATCH /api/nearfix/bookings/{id}/cancel` accepts optional `reason` for a customer before the deadline and before verified arrival. A provider, or a customer after the deadline or verified arrival, must provide a reason. Accepted cancellation atomically cancels the Pending job and active Start Work request. Normal cancellation is blocked once work starts. An unverified arrival never makes a charge eligible. Provider availability remains derived from active jobs and account/provider restrictions.

The assigned provider uses `PATCH /api/nearfix/provider/bookings/{id}/cancel` with a required reason.

## Start Work and completion

`PATCH /api/nearfix/jobs/{id}/start` creates an active customer approval request and returns a Pending job with `activeStartRequestId`. It does not start work. The customer calls `PATCH /api/nearfix/jobs/{id}/start/accept` or `/start/reject` with `requestId`; rejection also requires `reason`. `GET /api/nearfix/jobs/{id}/start/requests` exposes request status and timestamps. Approval transitions the job to InProgress. The provider then uses `/complete`, and the customer uses `/confirm` or `/completion/reject` with a mandatory reason. Rejection creates an Admin review record and leaves the job Disputed. Provider Busy status lasts through AwaitingConfirmation and Disputed.

The assigned provider reports GPS evidence at `POST /api/nearfix/jobs/{id}/arrival`. The customer reads report status at `GET /arrival`, then explicitly uses `PATCH /arrival/confirm` or `/arrival/dispute` with the report ID. This decision is separate from Start Work approval and is not required for starting work. Raw coordinates are stored in a private evidence table and omitted from ordinary responses. GPS evidence alone never verifies arrival.

## Administration and reminders

An active persisted Admin can read or update the LKR per km rate at `GET/PUT /api/admin/nearfix/settings/transport-charge`. Updates audit the previous and new rate. In-app notifications use the existing inbox; mobile push delivery is not implemented.

The lifecycle processor handles pending expiry, cancellation deadline reminders, Start Work reminders and expiry, and scheduled service reminders. Production hosting is enabled by default; deployment must apply the additive migrations first. Start Work reminder and expiry default to 5 and 10 minutes after request creation. Scheduled service reminders default to 30 minutes before service and target both participants. Expiry never starts or completes work. A unique notification key and recorded reminder state prevent duplicate sends.

The customer has 30 minutes from the provider's completion submission to accept or reject. At that deadline the lifecycle processor opens one Admin review for that submission and notifies active Admins. The job remains AwaitingConfirmation and the provider remains Busy. `POST /api/admin/nearfix/jobs/completion-review/{id}/no-confirmation` can open the same review only at or after the deadline. No other completion reminders are configured.

While work is InProgress, the booking customer can call `POST /api/nearfix/jobs/{id}/report-issue` with `{ "category": "ProviderLeft|WorkIncomplete|ProviderNotResponding|Other", "description": "..." }`. The description must contain 3 to 2000 characters. This creates an immutable issue record, moves the job to Disputed, and notifies the provider and active Admins. It does not complete, terminate, or charge the job.

An active persisted Admin uses `GET /api/admin/nearfix/jobs/completion-review` for the queue, `GET /{id}` for the latest completion review, and `GET /{id}/case` for the job, participants, issue reports, review history, decisions, and arrival evidence. The case response includes protected GPS coordinates and is never cached. `PATCH /{id}/review` with `{ "note": "..." }` records a review note without closing the job.

`PATCH /api/admin/nearfix/jobs/{id}/resolve-dispute` accepts `{ "outcome": "ResumeWork|VerifiedCompletion|TerminateIncomplete|ContinueInvestigation", "reason": "...", "evidenceSummary": "..." }`. `reason` is required for every outcome; `evidenceSummary` is additionally required for VerifiedCompletion. ResumeWork requires Disputed state. VerifiedCompletion and TerminateIncomplete require an eligible dispute or a completion timeout review after 30 minutes. ContinueInvestigation preserves the current state. Decisions create immutable resolution records and audit entries. ResumeWork returns to InProgress; VerifiedCompletion closes the job without a customer confirmation timestamp; TerminateIncomplete sets both job and booking to Terminated. Completed and Terminated release the active job reservation through the existing availability rules. No payment or partial billing is implied.

The new endpoints return 200 with the issue, case, or resolution record. Invalid bodies return 400, inactive or unauthorized actors return 403, other customers or unknown jobs return 404, and ineligible or repeated state changes return 409. Existing role policies also apply at the controller boundary. Job responses expose Admin verification and termination timestamps; booking responses and dashboards expose termination. NearFix notifications keep `referenceId` as the job ID and use an internal `eventId` to deduplicate each attempt or decision. Active statuses are Pending, InProgress, AwaitingConfirmation, and Disputed. Terminal statuses are Completed, Cancelled, and Terminated.
