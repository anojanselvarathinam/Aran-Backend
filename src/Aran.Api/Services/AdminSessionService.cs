using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public interface IAdminSessionService
{
    Task<AdminSessionCredentials> CreateAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken,
        DateTimeOffset? credentialVersion = null, bool checkCredentialVersion = false);
    Task<AdminRefreshResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken);
    Task<bool> RecordActivityAsync(ClaimsPrincipal principal, CancellationToken cancellationToken);
    Task<bool> LogoutAsync(ClaimsPrincipal principal, CancellationToken cancellationToken);
}

public sealed record AdminSessionCredentials(string RefreshToken, DateTimeOffset AbsoluteExpiresAtUtc);
public sealed record AdminRefreshResult(Guid UserId, string AccessToken, DateTimeOffset AccessExpiresAtUtc,
    string RefreshToken, DateTimeOffset AbsoluteExpiresAtUtc);

public sealed class AdminSessionService(AranDbContext db, IAuditLogWriter audit, TimeProvider clock,
    JwtTokenService jwt) : IAdminSessionService
{
    private static readonly TimeSpan InactivityLimit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AbsoluteLimit = TimeSpan.FromHours(24);
    private static readonly TimeSpan AccessLifetime = TimeSpan.FromMinutes(15);

    public async Task<AdminSessionCredentials> CreateAsync(Guid userId, Guid sessionId, CancellationToken ct,
        DateTimeOffset? credentialVersion = null, bool checkCredentialVersion = false)
    {
        if (userId == Guid.Empty || sessionId == Guid.Empty) throw new ArgumentException("Valid Admin session identifiers are required.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, userId, ct);
        if (checkCredentialVersion && await db.UserCredentials.Where(x => x.UserId == userId)
            .Select(x => x.PasswordChangedAt).SingleOrDefaultAsync(ct) != credentialVersion)
            throw new UnauthorizedAccessException("Credentials changed during authentication.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (!await IsActiveAdminAsync(userId, ct)) throw new UnauthorizedAccessException("Admin account is no longer eligible to sign in.");
        var refresh = NewRefreshToken(sessionId);
        var absoluteExpiry = now.Add(AbsoluteLimit);
        db.AdminSessions.Add(new AdminSession
        {
            SessionId = sessionId, UserId = userId, CreatedAtUtc = now, LastActivityAtUtc = now,
            AbsoluteExpiresAtUtc = absoluteExpiry
        });
        db.AdminSessionRefreshTokens.Add(new AdminSessionRefreshToken
        {
            RefreshTokenId = Guid.NewGuid(), SessionId = sessionId, TokenHash = Hash(refresh), CreatedAtUtc = now
        });
        StageAudit(userId, "adminSessionCreated");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new AdminSessionCredentials(refresh, new DateTimeOffset(absoluteExpiry, TimeSpan.Zero));
    }

    public async Task<AdminRefreshResult?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        if (!TryGetSessionId(refreshToken, out var sessionId)) return null;
        var hash = Hash(refreshToken);
        var owner = await (from candidate in db.AdminSessionRefreshTokens.AsNoTracking()
                           join owned in db.AdminSessions.AsNoTracking() on candidate.SessionId equals owned.SessionId
                           where candidate.TokenHash == hash && owned.SessionId == sessionId
                           select (Guid?)owned.UserId).SingleOrDefaultAsync(ct);
        if (owner is not Guid userId) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, userId, ct);
        var credential = await db.AdminSessionRefreshTokens.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (credential is null || credential.SessionId != sessionId) return null;
        var session = await db.AdminSessions.SingleOrDefaultAsync(x => x.SessionId == sessionId, ct);
        if (session is null) return null;
        var now = clock.GetUtcNow().UtcDateTime;

        if (credential.ConsumedAtUtc.HasValue)
        {
            await RevokeAsync(session, "refresh_reuse", now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        if (session.RevokedAtUtc.HasValue || session.AbsoluteExpiresAtUtc <= now
            || session.LastActivityAtUtc.Add(InactivityLimit) <= now
            || !await IsActiveAdminAsync(session.UserId, ct))
        {
            var reason = session.RevokedAtUtc.HasValue ? session.RevocationReason
                : session.AbsoluteExpiresAtUtc <= now ? "absolute_expiry"
                : session.LastActivityAtUtc.Add(InactivityLimit) <= now ? "inactivity" : "account_ineligible";
            await RevokeAsync(session, reason ?? "ineligible", now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        // The conditional write makes rotation single-use across backend instances. A concurrent
        // duplicate is treated as replay and revokes the session; clients should single-flight refresh.
        var consumed = await db.AdminSessionRefreshTokens.Where(x => x.RefreshTokenId == credential.RefreshTokenId
                && x.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.ConsumedAtUtc, now), ct);
        if (consumed != 1)
        {
            await db.Entry(session).ReloadAsync(ct);
            await RevokeAsync(session, "refresh_reuse", now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        var newRefresh = NewRefreshToken(sessionId);
        db.AdminSessionRefreshTokens.Add(new AdminSessionRefreshToken
        {
            RefreshTokenId = Guid.NewGuid(), SessionId = sessionId, TokenHash = Hash(newRefresh), CreatedAtUtc = now
        });
        var token = jwt.GenerateAccessToken(session.UserId, [new LoginRole("admin", "shared")],
            sessionId, new DateTimeOffset(session.AbsoluteExpiresAtUtc, TimeSpan.Zero));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new AdminRefreshResult(session.UserId, token.AccessToken, token.ExpiresAtUtc,
            newRefresh, new DateTimeOffset(session.AbsoluteExpiresAtUtc, TimeSpan.Zero));
    }

    public async Task<bool> RecordActivityAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetPrincipal(principal, out var userId, out var sessionId)
            || !HasAdminRole(principal) || !await IsActiveAdminAsync(userId, ct)) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        var session = await db.AdminSessions.SingleOrDefaultAsync(x => x.SessionId == sessionId
            && x.UserId == userId && x.RevokedAtUtc == null && x.AbsoluteExpiresAtUtc > now
            && x.LastActivityAtUtc > now.Subtract(InactivityLimit), ct);
        if (session is null) return false;
        session.LastActivityAtUtc = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> LogoutAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetPrincipal(principal, out var userId, out var sessionId)
            || !HasAdminRole(principal) || !await IsActiveAdminAsync(userId, ct)) return false;
        var session = await db.AdminSessions.SingleOrDefaultAsync(x => x.SessionId == sessionId && x.UserId == userId, ct);
        if (session is null) return false;
        if (session.RevokedAtUtc.HasValue) return true;
        await RevokeAsync(session, "logout", clock.GetUtcNow().UtcDateTime, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task RevokeAsync(AdminSession session, string reason, DateTime now, CancellationToken ct)
    {
        if (session.RevokedAtUtc.HasValue) return;
        session.RevokedAtUtc = now;
        session.RevocationReason = reason;
        StageAudit(session.UserId, "adminSessionRevoked");
        await db.SaveChangesAsync(ct);
    }

    private void StageAudit(Guid userId, string property) => audit.Stage(new AuditLogWriteRequest(userId,
        AuditModule.Shared, AuditAction.Updated, AuditEntityType.User, userId,
        NewValues: JsonSerializer.SerializeToElement(new Dictionary<string, bool> { [property] = true })));

    private async Task<bool> IsActiveAdminAsync(Guid userId, CancellationToken ct) =>
        await db.Users.AnyAsync(x => x.UserId == userId && x.AccountStatus == "active", ct)
        && await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct);

    private static string NewRefreshToken(Guid sessionId) => sessionId.ToString("N") + "." +
        Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static bool TryGetSessionId(string? token, out Guid sessionId)
    {
        sessionId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var dot = token.IndexOf('.');
        return dot == 32 && Guid.TryParseExact(token[..dot], "N", out sessionId) && sessionId != Guid.Empty
            && token.Length > dot + 1;
    }

    private static bool TryGetPrincipal(ClaimsPrincipal principal, out Guid userId, out Guid sessionId)
    {
        var hasUser = TryGetSingleGuidClaim(principal, "sub", out userId);
        var hasSession = TryGetSingleGuidClaim(principal, "sid", out sessionId);
        return hasUser && hasSession;
    }

    private static bool TryGetSingleGuidClaim(ClaimsPrincipal principal, string type, out Guid id)
    {
        id = Guid.Empty;
        var claims = principal.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll(type)).ToArray();
        return claims.Length == 1 && Guid.TryParse(claims[0].Value, out id) && id != Guid.Empty;
    }

    private static bool HasAdminRole(ClaimsPrincipal principal) => principal.FindAll("role").Any(x => x.Value == "admin")
        && principal.FindAll("role_scopes").Any(x => x.Value.Contains("\"roleCode\":\"admin\"", StringComparison.Ordinal)
            && x.Value.Contains("\"scope\":\"shared\"", StringComparison.Ordinal));
}
