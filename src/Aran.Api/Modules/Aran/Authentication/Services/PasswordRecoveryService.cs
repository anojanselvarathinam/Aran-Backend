using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class PasswordRecoveryService(AranDbContext db, IEmailOtpService otp, IEmailSender sender,
    PasswordHashingService passwords, TimeProvider clock)
{
    public async Task RequestAsync(string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var userId = await db.Users.Where(x => x.NormalizedLoginIdentifier == normalized)
            .Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
        if (userId is not Guid id) return;
        GeneratedEmailOtp generated;
        string recipient;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await AuthenticationLock.UserAsync(db, id, ct);
            var user = await db.Users.AsNoTracking().SingleAsync(x => x.UserId == id, ct);
            if (user.AccountStatus != "active" || !await db.UserCredentials.AnyAsync(x => x.UserId == id, ct)) return;
            var now = clock.GetUtcNow().UtcDateTime;
            var challenge = await db.PasswordRecoveryChallenges.SingleOrDefaultAsync(x => x.UserId == id, ct);
            if (challenge is not null && !OtpRetryPolicy.CanResend(
                new DateTimeOffset(now, TimeSpan.Zero),
                new DateTimeOffset(challenge.CreatedAtUtc, TimeSpan.Zero),
                challenge.SentAtUtc is { } sent ? new DateTimeOffset(sent, TimeSpan.Zero) : null,
                otp.ResendCooldown)) return;
            generated = otp.GenerateRecovery(id);
            if (challenge is null) { challenge = new() { UserId = id }; db.PasswordRecoveryChallenges.Add(challenge); }
            challenge.OtpHash = generated.OtpHash.ToArray();
            challenge.CreatedAtUtc = now;
            challenge.ExpiresAtUtc = now.Add(otp.ValidityPeriod);
            challenge.SentAtUtc = null;
            challenge.ConsumedAtUtc = null;
            // A new recovery attempt also supersedes any earlier reset authorization.
            await db.PasswordResetTokens.Where(x => x.UserId == id && x.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAtUtc, now), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            recipient = user.LoginIdentifier;
        }
        try
        {
            await sender.SendEmailAsync(recipient, "Your Aran password recovery code",
                $"Your password recovery code is {generated.OtpCode}. It expires in five minutes.", ct);
            await db.PasswordRecoveryChallenges.Where(x => x.UserId == id && x.OtpHash == generated.OtpHash && x.SentAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SentAtUtc, clock.GetUtcNow().UtcDateTime)
                    .SetProperty(x => x.FailedAttempts, 0), ct);
        }
        finally { CryptographicOperations.ZeroMemory(generated.OtpHash); }
    }

    public async Task<PasswordResetAuthorization?> VerifyAsync(string email, string code, CancellationToken ct)
    {
        if (code.Length != 6 || code.Any(c => c is < '0' or > '9')) return null;
        var normalized = email.Trim().ToLowerInvariant();
        var id = await db.Users.Where(x => x.NormalizedLoginIdentifier == normalized).Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
        if (id is null) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, id.Value, ct);
        if (!await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)) return null;
        var challenge = await db.PasswordRecoveryChallenges.SingleOrDefaultAsync(x => x.UserId == id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (challenge is null || challenge.SentAtUtc is null || challenge.ConsumedAtUtc is not null
            || challenge.ExpiresAtUtc <= now || challenge.FailedAttempts >= otp.MaximumFailedAttempts) return null;
        if (!otp.VerifyRecovery(id.Value, code, challenge.OtpHash))
        {
            challenge.FailedAttempts++;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        challenge.ConsumedAtUtc = now;
        var token = NewToken("reset");
        var expires = now.AddMinutes(10);
        db.PasswordResetTokens.Add(new() { TokenId = Guid.NewGuid(), UserId = id.Value, TokenHash = Hash(token),
            CreatedAtUtc = now, ExpiresAtUtc = expires });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(token, new DateTimeOffset(expires, TimeSpan.Zero));
    }

    public async Task<bool> ResetAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        var hash = Hash(request.ResetToken);
        var owner = await db.PasswordResetTokens.Where(x => x.TokenHash == hash).Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
        if (owner is not Guid id) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (!await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)) return false;
        var consumed = await db.PasswordResetTokens.Where(x => x.TokenHash == hash && x.ConsumedAtUtc == null && x.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAtUtc, now), ct);
        if (consumed != 1) return false;
        var credential = await db.UserCredentials.SingleOrDefaultAsync(x => x.UserId == id, ct);
        if (credential is null) return false;
        credential.PasswordHash = passwords.HashPassword(request.NewPassword);
        credential.PasswordChangedAt = new DateTimeOffset(now, TimeSpan.Zero);
        await db.MobileSessions.Where(x => x.UserId == id && x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, now), ct);
        await db.AdminSessions.Where(x => x.UserId == id && x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, now).SetProperty(x => x.RevocationReason, "password_reset"), ct);
        await db.PasswordResetTokens.Where(x => x.UserId == id && x.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAtUtc, now), ct);
        await db.PasswordRecoveryChallenges.Where(x => x.UserId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAtUtc, now), ct);
        await db.EmailOtpChallenges.Where(x => x.UserId == id && x.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAt, new DateTimeOffset(now, TimeSpan.Zero)), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    internal static string NewToken(string purpose) => purpose + "." +
        Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    internal static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
