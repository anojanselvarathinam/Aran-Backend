# Initial Admin account setup

The API has no public Admin registration path. Public registration accepts only the existing public role set; the terminal setup command uses the existing `admin` / `shared` role and password hasher.

From the repository root in PowerShell, run this command once for each account:

```powershell
dotnet run --project src/Aran.Api -- setup-admin
```

The command requests a display name, email, password, password confirmation, then requires typing `CREATE ADMIN`. Password entry is masked. The command displays only the configured database host and database name, and exits without starting the API server. Run it again for the second unique email. A third assignment is rejected with: `Maximum Admin account limit reached. Only two Admin accounts are permitted.` Existing Admin assignments, including inactive accounts, count. If the database already has more than two assignments, setup reports the conflict and does not remove or alter any account.

Supply the normal `ConnectionStrings:DefaultConnection` configuration through the project's existing secure environment or User Secrets setup. The command never asks for an Admin password as an argument or writes it to configuration. Do not paste Admin credentials into chat.

Each account is committed atomically with its active user, credential hash, profile, `admin` / `shared` role assignment, and a secret-free audit event. Duplicate emails are rejected without promoting an existing account. Provisioning serializes on the existing Admin role row. The additive migration `20261201000100_EnforceMaximumTwoAdminAccounts` adds a PostgreSQL trigger that locks that row and rejects a third account on all inserts or role changes to `user_roles`, including application code paths outside the setup command. The trigger does not clean existing data and does not protect against a database owner deliberately disabling or bypassing it.

## Admin authentication and session APIs

Password login remains `POST /api/auth/login`; email OTP request and verification remain at `POST /api/auth/otp/request` and `POST /api/auth/otp/verify`. Every successful Admin path (password or existing OTP) creates a separate persisted session. Non-Admin login response fields and behavior remain unchanged.

An Admin password or OTP login response has this shape (the access JWT and refresh credential are returned once):

```json
{
  "userId": "<Admin UUID>",
  "accessToken": "<15-minute bearer JWT>",
  "tokenType": "Bearer",
  "expiresAtUtc": "<UTC timestamp>",
  "roles": ["admin"],
  "refreshToken": "<opaque refresh credential>",
  "absoluteExpiresAtUtc": "<UTC timestamp, fixed at initial login>"
}
```

An Admin login response includes the existing access fields plus `refreshToken` and `absoluteExpiresAtUtc`. The access token expires after 15 minutes. Refresh credentials are opaque, random values associated with the `sid` session identifier; only SHA-256 hashes are stored. The refresh response shape is:

```json
{
  "accessToken": "<15-minute bearer JWT>",
  "tokenType": "Bearer",
  "expiresAtUtc": "<UTC timestamp>",
  "refreshToken": "<new opaque refresh credential>",
  "absoluteExpiresAtUtc": "<UTC timestamp, fixed at initial login>"
}
```

`POST /api/auth/admin/refresh` accepts `{"refreshToken":"<current credential>"}` and does not require an unexpired access token. It validates the persisted session, account status and current `admin/shared` role; rotates the refresh credential; and returns the response shown above. The absolute deadline is 24 hours after initial authentication and never moves. Each access JWT is limited to the smaller of 15 minutes and the remaining session lifetime. A prior refresh credential is single-use. Reuse revokes the associated session. Concurrent refresh calls using one credential have the same outcome: one rotation may win, while the duplicate is rejected and revokes the session as suspected replay. The Angular client must single-flight refresh calls and require a fresh login if a refresh call reports failure.

`POST /api/auth/admin/activity` requires a valid Admin access token and has no request body. It returns `204 No Content` and records the time of a meaningful foreground user interaction. The Angular app should call it after deliberate interaction with an operational view, not on a timer, passive page load, background polling, notification checks, or refresh. This signal is an application assertion; the backend cannot prove that a physical human generated a browser event. The route is rate limited.

`POST /api/auth/logout` requires a currently valid bearer token and returns `204 No Content`. It revokes only the session named by that JWT. Repeating logout for the same otherwise eligible session is safe. A revoked session's access JWT is rejected on the next protected Admin request, and its refresh credentials cannot be used. The endpoint does not provide cross-account or arbitrary session revocation.

Admin sessions expire after 30 minutes without a meaningful activity update or at the fixed 24-hour absolute expiry, whichever comes first. Refresh does not count as activity. Protected Admin requests check the JWT, live account status, persisted Admin role, session identifier, session owner, revocation state, activity deadline and absolute deadline. Old Admin JWTs without a valid persisted `sid` are denied. Already completed or in-flight business operations are not retroactively cancelled by logout or expiry.

## EF Core design-time database configuration

The EF design-time factory locates `src/Aran.Api` when invoked from the repository root and uses the API's normal configuration sources for database-connected commands: `appsettings.json`, `appsettings.{Environment}.json`, the API project's User Secrets in Development, environment variables, and forwarded command-line configuration. `ConnectionStrings:DefaultConnection` can be supplied as `ConnectionStrings__DefaultConnection`. The factory does not start the API or run its Development database probe.

EF design-time database access is disabled by default, even when a connection string is configured. This keeps migration generation and model checks connectionless and prevents a routine EF command from silently reaching whichever database happens to be configured. A command that opens a database connection is rejected with a credential-free error unless the current process has `ARAN_EF_ALLOW_DATABASE_CONNECTION=YES`. When opted in, the factory requires `ConnectionStrings:DefaultConnection`; it does not use a hard-coded or fallback database. Do not enable the opt-in until the selected environment and database are verified.

Use `--no-connect` to enumerate migration IDs without reading applied status:

```powershell
dotnet ef migrations list --no-connect --project src/Aran.Api --startup-project src/Aran.Api
```

For a status check or database update, configure the connection through the existing API User Secrets in Development or a process-scoped `ConnectionStrings__DefaultConnection` environment variable, then explicitly opt in. `dotnet ef` does not use `launchSettings.json` profiles; set the Development environment explicitly when relying on User Secrets:

```powershell
$previousAspNetEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousDotNetEnvironment = $env:DOTNET_ENVIRONMENT
$previousApproval = $env:ARAN_EF_ALLOW_DATABASE_CONNECTION
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ARAN_EF_ALLOW_DATABASE_CONNECTION = 'YES'
try {
    dotnet ef migrations list --project src/Aran.Api --startup-project src/Aran.Api
}
finally {
    if ($null -eq $previousAspNetEnvironment) { Remove-Item Env:ASPNETCORE_ENVIRONMENT -ErrorAction SilentlyContinue } else { $env:ASPNETCORE_ENVIRONMENT = $previousAspNetEnvironment }
    if ($null -eq $previousDotNetEnvironment) { Remove-Item Env:DOTNET_ENVIRONMENT -ErrorAction SilentlyContinue } else { $env:DOTNET_ENVIRONMENT = $previousDotNetEnvironment }
    if ($null -eq $previousApproval) { Remove-Item Env:ARAN_EF_ALLOW_DATABASE_CONNECTION -ErrorAction SilentlyContinue } else { $env:ARAN_EF_ALLOW_DATABASE_CONNECTION = $previousApproval }
}
```

For a one-command environment-variable configuration without putting the connection string in shell history, enter it at a secure prompt. This value exists in the current PowerShell process only; clear it after the authorized EF operation:

```powershell
$secureConnectionString = Read-Host 'Approved DefaultConnection' -AsSecureString
$connectionString = [System.Net.NetworkCredential]::new('', $secureConnectionString).Password
$previousApproval = $env:ARAN_EF_ALLOW_DATABASE_CONNECTION
$previousConnection = $env:ConnectionStrings__DefaultConnection
$env:ConnectionStrings__DefaultConnection = $connectionString
$env:ARAN_EF_ALLOW_DATABASE_CONNECTION = 'YES'
try {
    dotnet ef migrations list --project src/Aran.Api --startup-project src/Aran.Api
}
finally {
    if ($null -eq $previousConnection) { Remove-Item Env:ConnectionStrings__DefaultConnection -ErrorAction SilentlyContinue } else { $env:ConnectionStrings__DefaultConnection = $previousConnection }
    if ($null -eq $previousApproval) { Remove-Item Env:ARAN_EF_ALLOW_DATABASE_CONNECTION -ErrorAction SilentlyContinue } else { $env:ARAN_EF_ALLOW_DATABASE_CONNECTION = $previousApproval }
    $connectionString = $null
    $secureConnectionString.Dispose()
}
```

The API project's User Secrets are loaded automatically only in Development. Store `ConnectionStrings:DefaultConnection` through the approved local User Secrets workflow; never put a real connection string in source control, documentation, shell history, or logs. The same process-scoped setup and opt-in must wrap database updates below. Verify the selected environment and database before running an update.

## Database and deployment

`public.admin_sessions` stores `session_id`, `user_id`, UTC `created_at_utc`, `last_activity_at_utc`, `absolute_expires_at_utc`, optional `revoked_at_utc`, and a bounded `revocation_reason`. It contains no JWT, password or refresh token. `public.admin_session_refresh_tokens` stores a unique 64-character SHA-256 hash per issued refresh credential with UTC creation and consumption timestamps. Foreign keys cascade with the owning user/session. Expiry, ownership/revocation, and token-hash indexes support authorization, cleanup and rotation. Conditional consumption of the refresh credential is transactional and prevents two authorized PostgreSQL instances from both accepting the same token; replay revocation is committed with the token state.

Apply migrations in this exact order to each authorized environment before deploying code that requires sessions:

1. `20261201000100_EnforceMaximumTwoAdminAccounts`
2. `20261201113724_AddPersistedAdminSessions`
3. `20261201114749_AddAdminRefreshRotation`

For the authorized deployment operator, after explicitly configuring and verifying the target database as described above, apply each target sequentially from the repository root:

```powershell
$previousApproval = $env:ARAN_EF_ALLOW_DATABASE_CONNECTION
$env:ARAN_EF_ALLOW_DATABASE_CONNECTION = 'YES'
try {
    dotnet ef database update 20261201000100_EnforceMaximumTwoAdminAccounts --project src/Aran.Api --startup-project src/Aran.Api
    if ($LASTEXITCODE -ne 0) { throw 'Maximum Admin account migration failed; stopping before the next migration.' }
    dotnet ef database update 20261201113724_AddPersistedAdminSessions --project src/Aran.Api --startup-project src/Aran.Api
    if ($LASTEXITCODE -ne 0) { throw 'Persisted Admin sessions migration failed; stopping before the next migration.' }
    dotnet ef database update 20261201114749_AddAdminRefreshRotation --project src/Aran.Api --startup-project src/Aran.Api
    if ($LASTEXITCODE -ne 0) { throw 'Admin refresh rotation migration failed.' }
}
finally {
    if ($null -eq $previousApproval) { Remove-Item Env:ARAN_EF_ALLOW_DATABASE_CONNECTION -ErrorAction SilentlyContinue } else { $env:ARAN_EF_ALLOW_DATABASE_CONNECTION = $previousApproval }
}
```

These are prepared migrations only; they have not been applied to Supabase or another shared database. Apply them through the project's reviewed deployment migration process, then deploy the compatible API to all instances sharing that database. The second migration backfills any rows from the initial session-table migration before adding the absolute deadline constraints. Do not deploy the new API between these migrations.

Expired session cleanup can run as a bounded database maintenance operation. Retain consumed refresh hashes for 30 days after absolute expiry to preserve replay detection during the operational retention window, then delete expired session parents in small batches (refresh token rows cascade):

```sql
DELETE FROM public.admin_sessions
WHERE session_id IN (
  SELECT session_id FROM public.admin_sessions
  WHERE absolute_expires_at_utc < now() - interval '30 days'
  ORDER BY absolute_expires_at_utc
  LIMIT 500
);
```

Repeat only as scheduled maintenance until no rows are returned; do not run from request paths. UTC is used for all persisted lifecycle timestamps. No scheduler or external service is required.

## Angular requirements (not implemented)

- Provide an Admin login page only; no public Admin registration or Remember Me.
- Keep access and refresh credentials in application memory only. Do not use `localStorage`, `sessionStorage`, cookies for persistent login, or password storage.
- Require fresh authentication when a new application session starts. A full page reload loses in-memory credentials and requires login again.
- Renew access tokens before expiry only during an active valid session, with one in-flight refresh request at a time. Never automatically retry non-idempotent or sensitive operations such as SOS submissions after refresh.
- Send the activity call after deliberate foreground interaction. Do not let background polling, passive updates, or automatic refresh extend the inactivity timeout.
- Warn before inactivity and absolute expiry; clear all authentication state and redirect to login after logout or expiry/failure.
- Call `POST /api/auth/logout` on explicit logout and protect every Admin Dashboard route with authentication and role guards. Preserve unsaved work safely in the UI; do not persist sensitive SOS information insecurely.
- Browser closure discards in-memory credentials but is not a guaranteed server-side logout. The persisted session remains subject to inactivity, absolute expiry, and explicit revocation.

Manual Swagger exploration may use the login response's refresh credential for `/api/auth/admin/refresh`, call `/api/auth/admin/activity` with the returned bearer access token, and call `/api/auth/logout` before trying the revoked access token. Never paste real Admin credentials or tokens into shared logs or tickets. No manual Swagger testing was performed for this implementation.
