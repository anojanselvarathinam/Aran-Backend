# NearFix Admin read APIs

All paths below require a valid JWT with the `admin` role in the `shared` scope. The server also checks that the account remains active and the role remains assigned. Responses use JSON camel case. Invalid filters return 400, missing records 404, and revoked or inactive Admin access 403.

## Directory and case endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/api/admin/nearfix/dashboard/summary` | Platform summary with separately labelled real and simulated finance |
| GET | `/api/admin/nearfix/services/{id}/labour-charge` | Current configured fixed labour price and version |
| PUT | `/api/admin/nearfix/services/{id}/labour-charge` | Set a positive LKR labour price; appends an Admin audit/version record |
| GET | `/api/admin/nearfix/services/{id}/labour-charge/history` | Immutable price history with Admin and effective timestamp |
| GET | `/api/admin/nearfix/customers` | NearFix customer activity directory |
| GET | `/api/admin/nearfix/customers/{id}` | Safe customer profile and activity counts |
| GET | `/api/admin/nearfix/providers` | Provider directory, including inactive and unverified records |
| GET | `/api/admin/nearfix/providers/{id}` | Provider profile and activity counts |
| GET | `/api/admin/nearfix/bookings` | Booking directory, including cancellations |
| GET | `/api/admin/nearfix/bookings/{id}` | Booking state, cancellation, job, transport eligibility and consent |
| GET | `/api/admin/nearfix/bookings/{id}/history` | Status history, including cancellation reason |
| GET | `/api/admin/nearfix/jobs` | Job directory, including terminated jobs |
| GET | `/api/admin/nearfix/jobs/{id}` | Job status, confirmations, dispute and payment reference |
| GET | `/api/admin/nearfix/jobs/{id}/history` | Job status history |
| GET | `/api/admin/nearfix/jobs/completion-review` | Existing dispute queue, now paged |

Lists accept `page` (default 1) and `pageSize` (default 25, maximum 100) and return `{ "items": [], "page": 1, "pageSize": 25, "totalCount": 0 }`. They sort by stable identifier or newest creation time followed by identifier. `fromUtc` is inclusive and `toUtc` exclusive. `customers` accepts `status=active|inactive`, `search` (login identifier or display name), and registration dates. `providers` accepts `status`, `type=Pending|Verified|Rejected` for verification, `available`, `categoryId`, and `search`. `bookings` accepts `status`, `type=Advance|SameDay|Instant|Legacy`, `customerId`, `providerId`, `categoryId`, and dates. `jobs` accepts all seven job statuses, the participant IDs, category ID, and dates. The completion review queue accepts `page`, `pageSize`, `status=AwaitingConfirmation|Disputed`, `providerId`, and `customerId`.

Example: `GET /api/admin/nearfix/bookings?page=1&pageSize=25&status=Cancelled` returns a page of booking records with `reason`, `cancelledAtUtc`, `cancelledByUserId`, `jobId`, and consent fields. Exact customer and provider coordinates, contact details and authentication credentials are excluded. Raw GPS arrival evidence remains in the existing authorized case endpoint.

The public service catalog and service discovery responses expose the current fixed labour amount and price version. Booking creation and edits must echo both values; the server compares them with its current service row and rejects stale values for customer reconfirmation. Each booking retains its accepted amount and version, and acceptance creates the corresponding authorized job financial snapshot. Later Admin price changes do not change existing bookings or jobs. Services without a configured price remain visible but cannot be booked. Extra/material charges are not part of this price.

The customer directory identifies NearFix customers through booking activity because `normal_user` is a shared role. Accounts with no NearFix activity cannot currently be attributed to NearFix alone. Provider verification status is the existing provider field; pending role applications are separate. The dashboard defines Busy as an active provider with an active NearFix job, and Available as an active provider with the stored availability flag and no active job. Offline providers are counted in neither figure.

## Finance endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/api/admin/nearfix/payments` | All payment attempts, paged |
| GET | `/api/admin/nearfix/commissions` | Paid payment commission ledger, paged |
| GET | `/api/admin/nearfix/settings/commission/history` | Historical rate versions |
| GET | `/api/admin/nearfix/commissions/outstanding` | Paged provider finance summary |
| GET | `/api/admin/nearfix/providers/{id}/commission` | Provider commission summary |
| GET | `/api/admin/nearfix/providers/{id}/earnings` | Provider earnings summary |
| GET | `/api/admin/nearfix/earnings` | Platform finance summary |

Payments accept `page`, `pageSize`, `status=Paid|Failed|Pending|AwaitingCashConfirmation`, `method=Cash|Card`, `customerId`, `providerId`, `jobId`, `isSimulated`, and `fromUtc`/`toUtc` on attempt creation. Commissions accept the shared participant, job, simulation, and date filters. The existing commission settings GET and PUT remain unchanged. Each paid attempt retains its applicable `commissionVersionId`.

The finance summary uses paid records only. `realPaidLabourLkr` and `realPaidTransportLkr` exclude simulated payments. `realCommissionCalculatedLkr` is the commission charged by historical rate version. `realCommissionCollectedLkr` counts actual non-simulated card deductions and real allocations; it excludes simulated deductions. The current payment model marks every card attempt as simulated and has no real payment gateway, so current real commission collection is zero and simulated card allocations do not reduce real outstanding commission. `realOutstandingCommissionLkr` is calculated commission less actual collection. `simulatedCardPaymentsLkr`, `simulatedCommissionDeductionsLkr`, and `simulatedProviderEarningsLkr` are separate simulated figures. A cash receipt is provider receipt, not platform revenue. Provider net earnings are paid real labour plus paid real transport less calculated real commission; this is an accounting amount, not a bank payout.

Simulated card attempts accept only the backend token `NEARFIX_TEST_CARD_V1` and a separate simulated outcome. Raw card number, expiry, cardholder, and CVV fields are not accepted by the API or stored. The token does not itself imply payment success; existing Pending, Failed, and Paid simulation outcomes remain in force.

Example: `GET /api/admin/nearfix/payments?page=2&pageSize=25&status=Failed` returns `{ "items": [{ "paymentId": "…", "jobId": "…", "status": "Failed", "isSimulated": true, "commissionLkr": 0 }], "page": 2, "pageSize": 25, "totalCount": 26 }`.

## Monthly reports

`GET /api/admin/nearfix/reports/bookings`, `/reports/jobs`, and `/reports/finance` accept `from` and `toExclusive` as Sri Lanka calendar dates (`YYYY-MM-DD`). The server converts the boundaries to UTC. The response has `from`, `toExclusive`, and a `series` object. Each series contains `{ "year": 2026, "month": 11, "count": 1, "amountLkr": 0 }` rows, grouped in the database. Empty series are empty arrays; the dashboard summary supplies zero current totals.

- Booking series: `createdAtUtc`, `cancelledAtUtc`.
- Job series: `confirmedAtUtc`, `terminatedAtUtc`, `complaintCreatedAtUtc`.
- Finance series: `realPaidAtUtc`, `realCommissionCalculatedAtPaidUtc`, `realCommissionCollectedAtUtc`, `simulatedPaidAtUtc`, `simulatedProviderEarningsAtPaidUtc`. The response also includes `currentRealOutstandingCommissionLkr`, which is a current stock, not a historical monthly flow.

Historical outstanding commission snapshots are unavailable because the current ledger has no as-of snapshot API. Real transport totals currently remain zero until approved road-distance billing and final labour authorization exist. Simulated card values must never be presented as real receipts.

## Existing APIs reused

Continue using shared role management and role application review, provider reactivation, service catalog management, dispute resolution and case review, commission and transport settings, review moderation, complaint management, the individual notification inbox, and audit logs. Provider write and service category write routes remain guarded with 503. The category guard explicitly says administrator authorization was not configured for those writes; the restriction was left in place pending review of its full business and authorization rules.
