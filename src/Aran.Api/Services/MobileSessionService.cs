using System.Security.Claims;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class MobileSessionService(AranDbContext db, JwtTokenService jwt, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public async Task<LoginResponse?> CreateAsync(Guid userId, DateTimeOffset? credentialVersion, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, userId, ct);
        var version = await db.UserCredentials.Where(x => x.UserId == userId).Select(x => x.PasswordChangedAt).SingleOrDefaultAsync(ct);
        if (version != credentialVersion) return null;
        var roles = await RolesAsync(userId, ct);
        if (roles.Length == 0) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var session = new MobileSession { SessionId = Guid.NewGuid(), UserId = userId, CreatedAtUtc = now, ExpiresAtUtc = now.Add(Lifetime) };
        db.MobileSessions.Add(session);
        var result = Issue(session, roles, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<LoginResponse?> RefreshAsync(string token, CancellationToken ct)
    {
        if (!token.StartsWith("mobile.", StringComparison.Ordinal) || token.Length > 100) return null;
        var hash = PasswordRecoveryService.Hash(token);
        var owner = await (from candidate in db.MobileRefreshTokens
                           join owned in db.MobileSessions on candidate.SessionId equals owned.SessionId
                           where candidate.TokenHash == hash select (Guid?)owned.UserId).SingleOrDefaultAsync(ct);
        if (owner is not Guid id) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, id, ct);
        var credential = await db.MobileRefreshTokens.AsNoTracking().SingleAsync(x => x.TokenHash == hash, ct);
        var session = await db.MobileSessions.AsNoTracking().SingleAsync(x => x.SessionId == credential.SessionId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var roles = await RolesAsync(id, ct);
        if (credential.ConsumedAtUtc is not null || session.RevokedAtUtc is not null || session.ExpiresAtUtc <= now || roles.Length == 0)
        {
            await RevokeAsync(session.SessionId, now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        var consumed = await db.MobileRefreshTokens.Where(x => x.TokenId == credential.TokenId && x.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAtUtc, now), ct);
        if (consumed != 1)
        {
            await RevokeAsync(session.SessionId, now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        var result = Issue(session, roles, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<bool> LogoutAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!ReadId(principal, "sub", out var user) || !ReadId(principal, "msid", out var session)) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationLock.UserAsync(db, user, ct);
        if (!await db.MobileSessions.AnyAsync(x => x.SessionId == session && x.UserId == user, ct)) return false;
        await RevokeAsync(session, clock.GetUtcNow().UtcDateTime, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    // Called for every real JWT-authenticated request, including plain [Authorize] routes.
    // Tokens without a persistent session must log in again after this deployment.
    public async Task<bool> ValidateAccessAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!ReadId(principal, "sub", out var user)) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        if (principal.HasClaim("role", "admin"))
        {
            return !principal.HasClaim(x => x.Type == "msid") && ReadId(principal, "sid", out var adminSession)
                && await db.Users.AnyAsync(x => x.UserId == user && x.AccountStatus == "active", ct)
                && await db.UserRoles.AnyAsync(x => x.UserId == user && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct)
                && await db.AdminSessions.AnyAsync(x => x.SessionId == adminSession && x.UserId == user
                    && x.RevokedAtUtc == null && x.AbsoluteExpiresAtUtc > now && x.LastActivityAtUtc > now.AddMinutes(-30), ct);
        }
        if (principal.HasClaim(x => x.Type == "sid") || !ReadId(principal, "msid", out var session)) return false;
        if (!await db.MobileSessions.AnyAsync(x => x.SessionId == session && x.UserId == user
            && x.RevokedAtUtc == null && x.ExpiresAtUtc > now, ct)) return false;
        var roles = await RolesAsync(user, ct);
        var claimed = principal.FindAll("role").Select(x => x.Value).ToArray();
        return claimed.Length > 0 && claimed.All(x => roles.Any(r => r.RoleCode == x));
    }

    private async Task<LoginRole[]> RolesAsync(Guid user, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(x => x.UserId == user && x.AccountStatus == "active", ct)) return [];
        var roles = await db.UserRoles.Where(x => x.UserId == user)
            .Select(x => new LoginRole(x.Role.RoleCode, x.Role.Scope)).ToArrayAsync(ct);
        if (roles.Any(x => x.RoleCode == "admin")) return [];
        var verified = await db.Providers.AnyAsync(x => x.UserId == user && x.IsActive && x.VerificationStatus == ProviderVerificationStatus.Verified, ct);
        return roles.Where(x => (x.RoleCode, x.Scope) is ("normal_user", "shared") or ("donor", "rescuelink") or ("volunteer", "rescuelink")
            || (x.RoleCode, x.Scope) == ("service_provider", "nearfix") && verified).ToArray();
    }

    private LoginResponse Issue(MobileSession session, LoginRole[] roles, DateTime now)
    {
        var token = PasswordRecoveryService.NewToken("mobile");
        db.MobileRefreshTokens.Add(new() { TokenId = Guid.NewGuid(), SessionId = session.SessionId,
            TokenHash = PasswordRecoveryService.Hash(token), CreatedAtUtc = now });
        var expiry = new DateTimeOffset(session.ExpiresAtUtc, TimeSpan.Zero);
        var access = jwt.GenerateAccessToken(session.UserId, roles, expiresAtLimitUtc: expiry, mobileSessionId: session.SessionId);
        return new(session.UserId, access.AccessToken, "Bearer", access.ExpiresAtUtc,
            roles.Select(x => x.RoleCode).ToArray(), token, expiry);
    }

    private Task<int> RevokeAsync(Guid id, DateTime now, CancellationToken ct) => db.MobileSessions
        .Where(x => x.SessionId == id && x.RevokedAtUtc == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, now), ct);

    private static bool ReadId(ClaimsPrincipal principal, string type, out Guid id)
    {
        id = Guid.Empty;
        var claims = principal.FindAll(type).ToArray();
        return claims.Length == 1 && Guid.TryParse(claims[0].Value, out id) && id != Guid.Empty;
    }
}
