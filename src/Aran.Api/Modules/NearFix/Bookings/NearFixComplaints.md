# NearFix complaints API

All routes require a valid JWT and a persisted active account. Participant routes
require a shared `normal_user` or NearFix `service_provider` role. Admin routes
require the shared `admin` policy and a persisted active Admin role. Responses
use `Cache-Control: no-store`.

## Participant routes

| Method | Route | Request | Success |
| --- | --- | --- | --- |
| POST | `/api/nearfix/complaints` | `ComplaintSubmitRequest` JSON | 200 `ComplaintView` |
| GET | `/api/nearfix/complaints?page=1&pageSize=20` | Page 1–1,000,000; size 1–100 | 200 `ComplaintPage<ComplaintView>` |
| GET | `/api/nearfix/complaints/{id}` | Complaint UUID | 200 `ComplaintView` |
| GET | `/api/nearfix/complaints/{id}/history` | Complaint UUID | 200 `ComplaintHistoryView[]` |

`ComplaintSubmitRequest` requires a unique nonempty `idempotencyKey` UUID,
`category`, and a trimmed `description` of 3–4,000 characters. Optional fields
are `jobId`, `relatedJobIssueId`, and `relatedRatingId`. Only one related record
may be given, and it requires a job ID. Retrying the same key and content returns
the existing complaint. Reusing the key with different content returns 409.
Categories: `PaymentIssue`, `CommissionIssue`, `UserBehaviour`, `FraudReport`,
`TechnicalIssue`, `AccountIssue`, `Other`. Commission complaints require an
eligible provider. A supplied job must belong to the complainant. An issue must
have been reported by that account; a rating must have been reported by that
account through the existing rating-report flow.

Participant responses include the complaint ID, derived role, category,
description, optional references, status, final user-facing response, and
timestamps. History shows status transitions and any user-facing response.
Internal Admin reasons are omitted.

## Admin routes

| Method | Route | Request | Success |
| --- | --- | --- | --- |
| GET | `/api/admin/nearfix/complaints` | `page`, `pageSize`, optional `status`, `category`, `complainantRole` | 200 paginated `ComplaintAdminDetail` |
| GET | `/api/admin/nearfix/complaints/{id}` | Complaint UUID | 200 `ComplaintAdminDetail` |
| PATCH | `/api/admin/nearfix/complaints/{id}/start-review` | No body | 200 `ComplaintAdminDetail` |
| PATCH | `/api/admin/nearfix/complaints/{id}/resolve` | `ComplaintDecisionRequest` JSON | 200 `ComplaintAdminDetail` |
| PATCH | `/api/admin/nearfix/complaints/{id}/reject` | `ComplaintDecisionRequest` JSON | 200 `ComplaintAdminDetail` |

`ComplaintDecisionRequest` requires `reason` and `userResponse`, each trimmed
to 3–2,000 characters. Admin detail includes internal history and limited linked
record status/category. Existing Admin finance APIs remain the source for
payment and commission inspection.

Valid transitions: `Pending` → `UnderReview` → `Resolved` or `Rejected`.
Terminal decisions cannot be changed. Complaint decisions do not update jobs,
payments, commission, ratings, or provider availability.

The exception filter returns 400 for invalid input, 403 for denied access, 404
for records outside the caller's scope, and 409 for duplicate keys, conflicting
decisions, or concurrent writes. Authentication middleware may return 401 for
missing or invalid credentials.
