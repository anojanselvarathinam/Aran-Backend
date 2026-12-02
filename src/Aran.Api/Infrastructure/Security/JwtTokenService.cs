using System.Security.Cryptography;
using Aran.Api.Controllers;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Aran.Api.Infrastructure.Security;

public sealed class JwtTokenService
{
    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);

    private static readonly IReadOnlyDictionary<string, string> AllowedRoleScopes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["admin"] = "shared",
            ["normal_user"] = "shared",
            ["service_provider"] = "nearfix",
            ["donor"] = "rescuelink",
            ["volunteer"] = "rescuelink"
        };

    private readonly string _issuer;
    private readonly string _audience;
    private readonly SymmetricSecurityKey _signingKey;
    private readonly TimeProvider _clock;

    public JwtTokenService(IConfiguration configuration, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _issuer = GetRequiredSetting(configuration, "Jwt:Issuer");
        _audience = GetRequiredSetting(configuration, "Jwt:Audience");
        _signingKey = CreateSigningKey(GetRequiredSetting(configuration, "Jwt:SigningKey"));
        _clock = clock ?? TimeProvider.System;
    }

    public GeneratedJwtAccessToken GenerateAccessToken(
        Guid verifiedUserId,
        IReadOnlyList<LoginRole> verifiedRoles,
        Guid? existingAdminSessionId = null,
        DateTimeOffset? expiresAtLimitUtc = null,
        Guid? mobileSessionId = null)
    {
        if (verifiedUserId == Guid.Empty)
        {
            throw new ArgumentException("A verified user ID is required.", nameof(verifiedUserId));
        }

        ArgumentNullException.ThrowIfNull(verifiedRoles);

        if (verifiedRoles.Count == 0)
        {
            throw new ArgumentException("At least one verified role is required.", nameof(verifiedRoles));
        }

        var validatedRoles = verifiedRoles.Select(role =>
        {
            if (role is null ||
                !AllowedRoleScopes.TryGetValue(role.RoleCode, out var expectedScope) ||
                !string.Equals(role.Scope, expectedScope, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A login role has an invalid role and scope assignment.");
            }

            return (RoleCode: role.RoleCode, RoleScope: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["roleCode"] = role.RoleCode,
                ["scope"] = role.Scope
            });
        })
        .DistinctBy(role => role.RoleCode, StringComparer.Ordinal)
        .ToArray();

        var roleScopes = validatedRoles
            .Select(role => role.RoleScope)
            .ToArray();

        var isAdmin = validatedRoles.Any(role => role.RoleCode == "admin");
        if (mobileSessionId == Guid.Empty || mobileSessionId.HasValue && isAdmin)
            throw new ArgumentException("Mobile sessions cannot issue Admin tokens.", nameof(mobileSessionId));
        if (existingAdminSessionId == Guid.Empty || existingAdminSessionId.HasValue && !isAdmin)
            throw new ArgumentException("An existing session identifier is valid only for Admin tokens.", nameof(existingAdminSessionId));
        var adminSessionId = isAdmin ? existingAdminSessionId ?? Guid.NewGuid() : (Guid?)null;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [JwtRegisteredClaimNames.Sub] = verifiedUserId.ToString("D"),
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            ["role_scopes"] = roleScopes
        };
        if (adminSessionId.HasValue) claims["sid"] = adminSessionId.Value.ToString("D");
        if (mobileSessionId.HasValue) claims["msid"] = mobileSessionId.Value.ToString("D");

        claims["role"] = validatedRoles
            .Select(role => role.RoleCode)
            .ToArray();

        var issuedAtUtc = _clock.GetUtcNow();
        var expiresAtUtc = issuedAtUtc.Add(AccessTokenLifetime);
        if (expiresAtLimitUtc is DateTimeOffset limit && limit < expiresAtUtc) expiresAtUtc = limit;
        if (expiresAtUtc <= issuedAtUtc) throw new InvalidOperationException("The Admin session has expired.");
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Issuer = _issuer,
            Audience = _audience,
            IssuedAt = issuedAtUtc.UtcDateTime,
            NotBefore = issuedAtUtc.UtcDateTime,
            Expires = expiresAtUtc.UtcDateTime,
            SigningCredentials = new SigningCredentials(
                _signingKey,
                SecurityAlgorithms.HmacSha256),
            Claims = claims
        };

        var encodedToken = new JsonWebTokenHandler().CreateToken(tokenDescriptor);

        return new GeneratedJwtAccessToken(encodedToken, expiresAtUtc, adminSessionId);
    }

    private static string GetRequiredSetting(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Required JWT configuration setting '{key}' is missing.");
        }

        return value;
    }

    private static SymmetricSecurityKey CreateSigningKey(string configuredKey)
    {
        byte[] keyBytes;
        try
        {
            keyBytes = Convert.FromBase64String(configuredKey);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey must be a canonical Base64 value containing at least 32 random bytes.");
        }

        if (keyBytes.Length < 32 ||
            !string.Equals(Convert.ToBase64String(keyBytes), configuredKey, StringComparison.Ordinal))
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            throw new InvalidOperationException(
                "Jwt:SigningKey must be a canonical Base64 value containing at least 32 random bytes.");
        }

        return new SymmetricSecurityKey(keyBytes);
    }
}

public sealed record GeneratedJwtAccessToken(string AccessToken, DateTimeOffset ExpiresAtUtc, Guid? AdminSessionId = null);
