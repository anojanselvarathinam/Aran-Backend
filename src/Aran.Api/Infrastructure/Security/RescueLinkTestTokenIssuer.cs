using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Aran.Api.Infrastructure.Security;

/// <summary>
/// Issues HS256 tokens compatible with Program.cs JWT validation for RescueLink tests.
/// Uses Jwt:* settings (Base64 signing key) and Develop role_scope claim shape.
/// Does not replace <see cref="JwtTokenService"/> production issuance.
/// </summary>
public interface IRescueLinkTestTokenIssuer
{
    string CreateAccessToken(Guid subject, IEnumerable<string>? roles = null, Guid? adminSessionId = null,
        TimeSpan? lifetime = null, Guid? mobileSessionId = null);
}

public sealed class RescueLinkTestTokenIssuer(IConfiguration configuration) : IRescueLinkTestTokenIssuer
{
    private static readonly IReadOnlyDictionary<string, string> AllowedRoleScopes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["admin"] = "shared",
            ["normal_user"] = "shared",
            ["service_provider"] = "nearfix",
            ["donor"] = "rescuelink",
            ["volunteer"] = "rescuelink"
        };

    public string CreateAccessToken(
        Guid subject,
        IEnumerable<string>? roles = null,
        Guid? adminSessionId = null,
        TimeSpan? lifetime = null,
        Guid? mobileSessionId = null)
    {
        if (subject == Guid.Empty)
            throw new ArgumentException("Subject is required.", nameof(subject));

        var issuer = configuration["Jwt:Issuer"]
            ?? throw new InvalidOperationException("Configure Jwt:Issuer.");
        var audience = configuration["Jwt:Audience"]
            ?? throw new InvalidOperationException("Configure Jwt:Audience.");
        var signingKey = CreateSigningKey(configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Configure Jwt:SigningKey."));

        var roleCodes = (roles ?? ["normal_user"])
            .Select(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase) ? "admin" : r)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var role in roleCodes)
        {
            if (!AllowedRoleScopes.ContainsKey(role))
                throw new ArgumentException($"Unsupported role '{role}'.", nameof(roles));
        }

        var isAdmin = roleCodes.Contains("admin", StringComparer.Ordinal);
        if (adminSessionId == Guid.Empty || adminSessionId.HasValue && !isAdmin)
            throw new ArgumentException("An admin session is valid only for admin tokens.", nameof(adminSessionId));
        if (mobileSessionId == Guid.Empty || mobileSessionId.HasValue && (isAdmin || adminSessionId.HasValue))
            throw new ArgumentException("A mobile session is valid only for non-admin tokens.", nameof(mobileSessionId));

        var roleScopes = roleCodes.Select(role => JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["roleCode"] = role,
            ["scope"] = AllowedRoleScopes[role]
        })).ToArray();

        var claims = new List<System.Security.Claims.Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject.ToString("D")),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };
        foreach (var role in roleCodes)
            claims.Add(new("role", role));
        foreach (var scope in roleScopes)
            claims.Add(new("role_scopes", scope));
        if (adminSessionId is Guid sid && sid != Guid.Empty)
            claims.Add(new("sid", sid.ToString("D")));
        if (mobileSessionId is Guid msid && msid != Guid.Empty)
            claims.Add(new("msid", msid.ToString("D")));

        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromHours(1)),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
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
