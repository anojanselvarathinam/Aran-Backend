# RescueLink frontend integration (Flutter + Angular)

Base URL: `/api/rescuelink`  
Auth: `Authorization: Bearer <jwt>`  
JSON enums: **numeric** (no string enum converter).

## Shared rules

- Public disaster/shelter/preparedness reads require no token.
- User relief routes require an authenticated subject (`sub` / name identifier).
- Admin routes require role claim `Admin`.
- Owner responses never include `adminNotes` or status-history actor/note fields.
- Evacuation guidance responses include a safety disclaimer and never guarantee route safety.
- Humanitarian relief has no payment fields.

## Flutter

1. Store access tokens securely (e.g. `flutter_secure_storage`); never log tokens.
2. Use one `Dio`/`http` client with an interceptor that attaches the bearer token.
3. Map numeric enums explicitly, e.g. `urgency: 2` for High; `verificationStatus: 1` for Verified; `publicationStatus: 2` for Published.
4. For multilingual UI, prefer `titleEnglish` / `titleSinhala` / `titleTamil` (and content equivalents) based on locale.
5. Treat `GET /admin/reports/sos` and `GET /admin/reports/donations-deliveries` 501 responses as unavailable integrations, not client bugs.
6. Shelter guidance list: show `disclaimer` prominently before guidance items.

## Angular

1. Provide an `HttpInterceptor` that adds `Authorization` for authenticated routes only.
2. Prefer typed interfaces matching response DTOs (user vs admin relief shapes differ).
3. Use reactive forms with validators matching DTO ranges (affectedPersonCount 1..100000; coordinate pairs both set or both null).
4. Admin disaster create returns 201 with Location under `/admin/disasters/{id}`; public GET remains 404 until verified+published.
5. Dashboard field is `sos` (null when unavailable), not `s`.

## Endpoint matrix (23)

| Method | Path | Auth |
|--------|------|------|
| GET | /disasters | Public |
| GET | /disasters/{id} | Public |
| GET | /preparedness | Public |
| POST | /admin/disasters | Admin |
| PUT | /admin/disasters/{id} | Admin |
| PATCH | /admin/disasters/{id}/status | Admin |
| GET | /shelters | Public |
| GET | /shelters/{id} | Public |
| GET | /evacuation-guidance | Public |
| POST | /admin/shelters | Admin |
| PUT | /admin/shelters/{id} | Admin |
| PUT | /admin/shelters/{id}/evacuation-guidance | Admin |
| POST | /relief-requests | User |
| GET | /relief-requests/me | User |
| GET | /relief-requests/{id} | User/Admin |
| PATCH | /relief-requests/{id} | Owner |
| GET | /admin/relief-requests | Admin |
| PATCH | /admin/relief-requests/{id}/review | Admin |
| PATCH | /admin/relief-requests/{id}/status | Admin |
| GET | /admin/dashboard/summary | Admin |
| GET | /admin/reports/sos | Admin (501) |
| GET | /admin/reports/relief | Admin |
| GET | /admin/reports/donations-deliveries | Admin (501) |
