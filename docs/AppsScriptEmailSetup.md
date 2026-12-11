# Olympus email relay — academic testing

Opt-in HTTPS transport for Render Free, preserving the default SMTP implementation.
No database migrations or OTP security changes. Apps Script is quota-limited;
this is not a production emergency service.

## Owner setup

1. Sign in at https://script.google.com/ using the authorized Olympus Gmail account.
   Create a dedicated project named Olympus OTP Service. Copy `deploy/apps-script/Code.gs`
   into its Code.gs and save.
2. Generate a fresh 32-byte secret locally in PowerShell:
   ```powershell
   $b = New-Object byte[] 32; $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($b); $rng.Dispose(); [BitConverter]::ToString($b).Replace('-', '').ToLowerInvariant()
   ```
   Keep the 64 hex characters private. Never reuse a JWT, OTP, database or SMTP secret.
3. Project Settings > Script properties: add `EMAIL_RELAY_SECRET` with that value.
   Do not clear `EMAIL_RELAY_RECENT` while the relay is active. Restrict editor access.
4. Select `authorizeMail`, Run, and review and authorize MailApp for the owner account.
   This does not send mail.
5. Deploy > New deployment > Web app. Execute as Me (Olympus account).
   Access: Anyone, including anonymous callers. If this is disallowed, stop rather
   than weakening the signed-request checks. The web app must retain all HMAC,
   timestamp, nonce and quota checks. Copy the HTTPS `/exec` deployment URL, not `/dev`.
   For later edits, update the deployment version.

## Test before deployment

Run `dotnet test tests/Aran.UnitTests/Aran.UnitTests.csproj --filter FullyQualifiedName~AppsScriptEmailSenderTests`.
Use only the authorized testing environment. Never connect these tests to the original database.
Run the full unit suite after verifying it is configured for isolated test data.

## Render testing service only

Keep original service unchanged. Ensure `olympus-backend-testing` uses Aran-Testing.
Disable test Auto-Deploy before changing the test branch to `fix/email-delivery`.
Set these variables in the testing service before deploying that branch:

| Key | Value |
| --- | --- |
| Email__Transport | AppsScript |
| AppsScript__Url | Copied HTTPS /exec URL |
| AppsScript__Secret | Same new 64-character secret |
| Email__TestRecipient | Optional development-only test address |

Do not use Smtp__Port=443. SMTP variables remain available for local SMTP mode.
The existing `/api/health/smtp-test` endpoint remains Development-only and
admin-protected; never change Render to Development to expose it.

Verify real inbox delivery for registration, resend, email OTP login, password
recovery/reset, provider approval/rejection, and controlled inactivity reminders.
Verify incorrect, expired, and reused OTP rejection. Check old password rejection
and new password login after reset. Existing pending users should use resend and
normal verification, not a manually changed account status.

Verify unsigned, expired, tampered and replayed relay requests fail without mail.
The script retains nonce reservations for five minutes, accepts timestamps within
two minutes, and allows at most 30 signed attempts per five minutes per project,
subject to MailApp quotas. A positive JSON acknowledgement confirms MailApp
submission, not inbox delivery. No automatic retry is performed.

## Release / rollback

Obtain team approval after testing. Coordinate rotation of previously shared secrets
before original deployment; OTP key rotation may invalidate pending codes and pickup
credentials, JWT rotation may invalidate sessions. Do not replace keys casually.
Prefer a separate Apps Script project and secret for the original service; account
sending quotas remain shared if using the same Gmail account. Keep existing worker
settings unchanged. Merge through the approved release process only; the live
branch has Auto-Deploy enabled. Roll back code/config together if required.

References: https://render.com/docs/free ;
https://developers.google.com/apps-script/guides/web ;
https://developers.google.com/apps-script/guides/content ;
https://developers.google.com/apps-script/guides/services/quotas .
