# Angular Admin SOS developer prompt

Implement the Admin SOS monitoring UI in the Angular checkout. The backend repository's sibling directory did not contain `Aran-Angular-Frontend`, so the brief's component paths could not be inspected or verified. Its named paths are the intended targets to check when the Angular checkout is available:

- `src/app/features/rescuelink/sos-management/sos-monitoring.component.ts`
- `src/app/features/rescuelink/sos-management/sos-monitoring.component.html`

Do not place a public SOS map or contact directory in the user-facing RescueLink UI. Use the existing Admin route and shared Admin session/auth client.

## Routes

- `GET /api/admin/sos?page=1&pageSize=25&status=AwaitingReview` — paged list. `status` is optional and may be `AwaitingReview`, `UnderReview`, or `Reviewed`. Response: `{page,pageSize,total,items}`. Items include request id, reporter type, for-self flag, affected person name, category, coarse/manual location description, nearby landmark, exact submitted coordinates, affected count, urgency, review status, server receipt status, SMS statuses, and received time. It does not include phone numbers.
- `GET /api/admin/sos/{id}` — request detail and history. Includes original coordinates and any corrected coordinates/reason/provenance, plus the reporter and affected-person phone numbers for authorized Admin review. The selected personal emergency-contact numbers are not returned to Admin.
- `PATCH /api/admin/sos/{id}/review` — body `{"status":"UnderReview","note":"Human review started"}`. Allowed states: `AwaitingReview`, `UnderReview`, `Reviewed`. Human review only; do not add rejection automation, volunteer assignment, dispatch, or agency integration.
- `PATCH /api/admin/sos/{id}/location` — body `{"latitude":6.91,"longitude":79.81,"reason":"Confirmed during call"}`. The original submitted coordinates stay unchanged; correction actor, time, reason, and values are retained in history.

Dashboard summary also includes a `sos` total and counts by review status at `GET /api/rescuelink/admin/dashboard/summary`.

## UI requirements

Show new requests first, with review status, received time, category, urgency, affected count, and a map link/marker for authorized Admins. Add paging and review-status filter. Detail view must distinguish submitted location from Admin-corrected location and show the correction reason and reviewer/time in history. Keep server receipt separate from client-reported SMS status and human review. Show reporter/affected-person contact numbers only in the authenticated Admin detail view; never display saved personal emergency-recipient numbers. Label the configured receiver as the Olympus project demonstration receiver; never describe it as an emergency agency.

## Admin verification

Use a synthetic SOS and an Admin token in the isolated development environment. Verify list filters/paging, detail and history, review transitions, correction provenance, and that non-Admin accounts receive `403`. Do not use emergency-service phone numbers, dispatch workflows, or real personal information.
