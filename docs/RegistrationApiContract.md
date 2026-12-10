# Customer registration API contract

Configure the Flutter API base URL per environment (for example, `https://<api-host>`). Send JSON with `Content-Type: application/json`. No bearer token is required for these endpoints.

## Register

`POST /api/auth/register`

```json
{"email":"customer@example.com","password":"ValidPassword123!","displayName":"Customer Name","role":"normal_user","mobileNumber":"0771234567","acceptTerms":true,"acceptPrivacy":true}
```

The password must be 12–128 characters; display name at most 100; email valid and at most 254. The mobile number must be a Sri Lankan mobile number beginning `07`, `947`, or `+947`, followed by eight digits. Spaces and hyphens are accepted and the stored value is normalized to `+947XXXXXXXX`. Terms and Privacy must each be `true`; the acceptance timestamps are stored on the profile. Public `admin` registration is rejected.

`201 Created`:

```json
{"userId":"00000000-0000-0000-0000-000000000001","role":"normal_user","accountStatus":"pending","verificationRequired":true}
```

The user cannot log in while pending. The code is sent by email and is never returned by the API. Delivery may fail after account creation; use resend after the cooldown.

`400` covers invalid fields, mobile or consent, and forbidden roles. `409` means the email is already registered. `429` means the rate limit was exceeded. `500` means the operation failed. Example error: `{"message":"A valid Sri Lankan mobile number and Terms and Privacy acceptance are required."}`. ASP.NET validation errors use ValidationProblemDetails with an `errors` object.

## Verify registration code

`POST /api/auth/register/verify-otp`

```json
{"email":"customer@example.com","otp":"123456"}
```

`200 OK`: `{"message":"Email verified. You can now log in if your account is approved."}`. The `normal_user` account becomes active. No access token is returned and Flutter should navigate to Login. The six digit code expires in five minutes, permits at most five failed attempts, and cannot be reused. `400` for invalid, expired, or consumed code: `{"message":"The registration code is invalid or expired."}`. `429` for rate limiting; `500` for a server failure. Provider and volunteer accounts remain pending approval after email verification.

## Resend registration code

`POST /api/auth/register/resend-otp`

```json
{"email":"customer@example.com"}
```

`202 Accepted`: `{"message":"If the address is eligible, a registration code will be sent."}`. This response is identical for unknown and ineligible addresses. Resend is allowed after 60 seconds. A new code invalidates the old one. `400` for malformed email; `429` for rate limiting.

## Flutter flow

Registration screen → Register → email code screen → Verify → Login screen → `POST /api/auth/login` → authenticated home. The registration screen should show field validation and allow resend after 60 seconds. `GET /api/profiles/me` requires the login bearer token and is available after successful login.

## Deployment prerequisites

Apply the 13 previously pending migrations in order, then `AddRegistrationVerification`; the new registration endpoints require its profile columns and challenge table. Keep `pending-migrations.sql` unchanged. Existing active accounts remain active. Configure the existing SMTP settings and `Otp:HashingKey` with secure values through environment configuration; do not put secrets in Flutter or source files. Review a verified database backup before applying migrations. No live database or email delivery was tested here.
