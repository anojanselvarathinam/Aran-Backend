using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services.ExternalLogin;

public enum ExternalLoginOutcome
{
    Authenticated,
    UnsupportedProvider,
    NotConfigured,
    InvalidToken,
    EmailRequired,
    EmailNotVerified,
    /// <summary>The email belongs to an account that must sign in another way.</summary>
    UsePasswordLogin,
    AccountNotEligible,
}

public sealed record ExternalLoginResult(ExternalLoginOutcome Outcome, LoginResponse? Response = null);

/// <summary>
/// Signs a user in with a verified Google or Facebook identity.
///
/// - A known provider account signs in to its linked Aran user.
/// - A new provider account with a verified email links to the active Aran
///   account with that email (Google only; Facebook-to-password accounts must
///   use the password), or creates a new normal_user account.
/// - A new Facebook account without an email (made with a phone number) gets
///   its own normal_user account keyed by its Facebook user id.
/// - Admin accounts can never sign in this way.
/// Provider (service_provider) access still comes only from an approved
/// role application, exactly as with password sign-in.
/// </summary>
public sealed class ExternalLoginService(
    AranDbContext db,
    IEnumerable<IExternalIdentityVerifier> verifiers,
    MobileSessionService sessions,
    TimeProvider clock)
{
    public async Task<ExternalLoginResult> LoginAsync(string provider, string token, CancellationToken ct)
    {
        var verifier = verifiers.FirstOrDefault(x =>
            string.Equals(x.Provider, provider?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (verifier is null) return new(ExternalLoginOutcome.UnsupportedProvider);
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192) return new(ExternalLoginOutcome.InvalidToken);

        ExternalIdentity? identity;
        try { identity = await verifier.VerifyAsync(token.Trim(), ct); }
        catch (ExternalLoginNotConfiguredException) { return new(ExternalLoginOutcome.NotConfigured); }
        if (identity is null) return new(ExternalLoginOutcome.InvalidToken);

        var now = clock.GetUtcNow();
        var link = await db.UserExternalLogins.SingleOrDefaultAsync(
            x => x.Provider == identity.Provider && x.ProviderUserId == identity.ProviderUserId, ct);

        Guid userId;
        if (link is not null)
        {
            userId = link.UserId;
            link.LastUsedAtUtc = now;
            await db.SaveChangesAsync(ct);
        }
        else
        {
            var resolved = await LinkOrCreateAsync(identity, now, ct);
            if (resolved.Outcome != ExternalLoginOutcome.Authenticated) return new(resolved.Outcome);
            userId = resolved.UserId;
        }

        var user = await db.Users.AsNoTracking()
            .Include(x => x.UserRoles).ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (user is null || user.AccountStatus != "active" || IsAdmin(user))
            return new(ExternalLoginOutcome.AccountNotEligible);

        var credentialVersion = await db.UserCredentials.Where(x => x.UserId == userId)
            .Select(x => x.PasswordChangedAt).SingleOrDefaultAsync(ct);
        var response = await sessions.CreateAsync(userId, credentialVersion, ct);
        return response is null
            ? new(ExternalLoginOutcome.AccountNotEligible)
            : new(ExternalLoginOutcome.Authenticated, response);
    }

    private async Task<(ExternalLoginOutcome Outcome, Guid UserId)> LinkOrCreateAsync(
        ExternalIdentity identity, DateTimeOffset now, CancellationToken ct)
    {
        // A Facebook account made with a phone number has no email. It still gets
        // its own account, identified by the Facebook user id on a reserved
        // ".invalid" domain that can never receive mail or match a real account.
        var facebookWithoutEmail = identity.Provider == "facebook" && string.IsNullOrWhiteSpace(identity.Email);
        if (!facebookWithoutEmail)
        {
            if (string.IsNullOrWhiteSpace(identity.Email)) return (ExternalLoginOutcome.EmailRequired, default);
            if (!identity.EmailVerified) return (ExternalLoginOutcome.EmailNotVerified, default);
        }

        var email = facebookWithoutEmail ? FacebookPlaceholderIdentifier(identity.ProviderUserId) : identity.Email!.Trim();
        var normalized = email.ToLowerInvariant();
        var existing = await db.Users
            .Include(x => x.Credential)
            .Include(x => x.UserRoles).ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(x => x.NormalizedLoginIdentifier == normalized, ct);

        if (existing is not null)
        {
            if (existing.AccountStatus != "active" || IsAdmin(existing))
                return (ExternalLoginOutcome.AccountNotEligible, default);
            // A matching email alone never links an existing account: the user
            // signs in to it the way it was created. Accounts are mapped only by
            // the provider's stable subject id (the link row above).
            return (ExternalLoginOutcome.UsePasswordLogin, default);
        }

        var role = await db.Roles.SingleOrDefaultAsync(x => x.RoleCode == "normal_user" && x.Scope == "shared", ct);
        if (role is null) return (ExternalLoginOutcome.AccountNotEligible, default);

        var user = new User
        {
            UserId = Guid.NewGuid(),
            LoginIdentifier = email,
            NormalizedLoginIdentifier = normalized,
            AccountStatus = "active",
            CreatedAt = now,
            UpdatedAt = now,
        };
        user.Profile = new UserProfile
        {
            User = user,
            DisplayName = !string.IsNullOrWhiteSpace(identity.DisplayName)
                ? identity.DisplayName.Trim()
                : facebookWithoutEmail ? "Facebook user" : email.Split('@')[0],
            CreatedAt = now,
            UpdatedAt = now,
        };
        user.UserRoles.Add(new UserRole { User = user, RoleId = role.RoleId, AssignedAt = now });
        db.Users.Add(user);
        db.UserExternalLogins.Add(NewLink(user.UserId, identity, facebookWithoutEmail ? null : email, now));

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request created the same account or link first.
            db.ChangeTracker.Clear();
            var winner = await db.UserExternalLogins.AsNoTracking().SingleOrDefaultAsync(
                x => x.Provider == identity.Provider && x.ProviderUserId == identity.ProviderUserId, ct);
            return winner is null
                ? (ExternalLoginOutcome.UsePasswordLogin, default)
                : (ExternalLoginOutcome.Authenticated, winner.UserId);
        }
        return (ExternalLoginOutcome.Authenticated, user.UserId);
    }

    /// <summary>Sign-in identifier for a Facebook account that shared no email.</summary>
    internal static string FacebookPlaceholderIdentifier(string facebookUserId) =>
        $"facebook-{facebookUserId.Trim()}@facebook.invalid";

    private static UserExternalLogin NewLink(Guid userId, ExternalIdentity identity, string? email, DateTimeOffset now) => new()
    {
        ExternalLoginId = Guid.NewGuid(),
        UserId = userId,
        Provider = identity.Provider,
        ProviderUserId = identity.ProviderUserId,
        Email = email,
        CreatedAtUtc = now,
        LastUsedAtUtc = now,
    };

    private static bool IsAdmin(User user) => user.UserRoles.Any(x => x.Role?.RoleCode == "admin");
}
