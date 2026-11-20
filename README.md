# Aran-Backend
## Run NearFix locally

Use a private, disposable SQL Server LocalDB database with both existing EF Core
migrations already applied. From the repository root, replace the instance and
database placeholders and run this in PowerShell. The override applies to the
current shell and is inherited by the API process.

```powershell
$previousAranDb = $env:ConnectionStrings__AranDb
try {
    $env:ConnectionStrings__AranDb = 'Server=(localdb)\<LOCALDB_INSTANCE>;Database=<DATABASE_NAME>;Integrated Security=True;'
    dotnet run --project src/Aran.Api
}
finally {
    if ($null -eq $previousAranDb) {
        Remove-Item Env:ConnectionStrings__AranDb -ErrorAction SilentlyContinue
    } else {
        $env:ConnectionStrings__AranDb = $previousAranDb
    }
}
```

In a second terminal, replace `<STARTUP_URL>` with the local URL printed by
startup and call the endpoint without a bearer token.

```powershell
curl.exe "<STARTUP_URL>/api/nearfix/service-categories"
```

Expect HTTP `200 OK` and a JSON array. A populated response includes only active
categories, each with `id` and `name`, sorted by name. HTTP `200` with `[]` is
valid when there are no active categories.

Press Ctrl+C in the API terminal to stop it. The `finally` block clears the
temporary override or restores its previous value.

### NearFix route availability

- **Available by default** - `GET /api/nearfix/service-categories` allows
  anonymous requests.
- **Feature-flagged** - `GET /api/nearfix/bookings/{bookingId}` (Booking Summary)
  is off by default. Normal startup registers it when
  `NearFix:BookingSummary:Enabled` is `true` and JWT validation is configured.
  Requests require authentication.
- **Test-host only** - `POST /api/nearfix/bookings` (booking creation) and the
  other booking workflow routes are registered by test hosts. Booking creation
  remains test-only pending decisions on provider offerings, explicit service-area
  coverage, and ownership of that data.

  For authenticated chat history in a test host, start with
  `GET /api/nearfix/bookings/{bookingId}/messages?limit=20`.
  `limit` accepts integers from 1 to 100. When another page exists, follow the
  relative URL in the `Link` header with `rel="next"`. Omit both `limit` and
  `cursor` to get the original full array, ordered by creation time and then
  message ID.

### Verify Booking Summary locally

`GET /api/nearfix/bookings/{bookingId}` is off by default. These tests enable it
only in isolated test configuration and exercise normal API startup.

- `NormalStartup_RegistersProtectedBookingSummaryWithValidJwtConfiguration`
  verifies that the route is registered and an unauthenticated request gets
  `401`. It needs no database.
- `NormalStartup_AuthorizesBookingSummaryWithSqlServerActorMappings` is the
  opt-in LocalDB test. It expects `200` with the booking summary for the mapped
  customer, and identical empty `404` responses for an unrelated mapped user
  and a nonexistent booking.

Before opting in, verify that `<LOCALDB_INSTANCE>` and `<DATABASE_NAME>` are the
private, disposable target designated by `CreateDisposableConnection()` in
`BookingSummaryLocalDbTests.cs`, with both existing migrations already applied.
The helper uses the instance and database defined in the test source. An
application connection override does not select a different test target.

From the repository root, run the opt-in test in a dedicated PowerShell session.

```powershell
$env:ARAN_RUN_BOOKING_NORMAL_STARTUP_LOCALDB_HTTP_TEST = '1'
try {
    dotnet test tests/Aran.UnitTests/Aran.UnitTests.csproj --filter 'FullyQualifiedName~NormalStartup_AuthorizesBookingSummaryWithSqlServerActorMappings'
}
finally {
    Remove-Item Env:ARAN_RUN_BOOKING_NORMAL_STARTUP_LOCALDB_HTTP_TEST -ErrorAction SilentlyContinue
}
```

These checks use test-only keys and synthetic data. Verification of a real
issuer or deployment is outside their scope. Booking creation remains test-only.
