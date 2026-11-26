# Aran-Backend
## Configure the NearFix database

The API uses PostgreSQL. Supply the connection string outside the repository via
the environment variable `ConnectionStrings__DefaultConnection` or the .NET
development user-secrets key `ConnectionStrings:DefaultConnection` for
`src/Aran.Api`.

The PostgreSQL baseline and snapshot live in
`src/Aran.Api/Infrastructure/Persistence/PostgreSqlMigrations`. The legacy SQL
Server migrations in `Migrations` belong to `AranDbContext`. Use
`PostgreSqlAranDbContext` explicitly for PostgreSQL EF commands.

Run these commands from the repository root to review the baseline offline.

```powershell
dotnet ef migrations list --no-connect --context PostgreSqlAranDbContext --project src/Aran.Api
dotnet ef migrations script --idempotent --context PostgreSqlAranDbContext --project src/Aran.Api
```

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

### Verify locally without a database

The safe default test suite covers startup, JWT and workflow behavior using
test fixtures. SQL Server LocalDB tests are legacy and do not verify PostgreSQL.
The PostgreSQL model and query-generation tests do not open a connection.
