using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Aran.Api.Infrastructure.Security;

/// <summary>
/// Issues HS256 tokens compatible with Program.cs JWT validation for local/test use.
/// Does not replace the shared production identity provider.
/// </summary>
public interface IJwtTokenService
{
    string CreateAccessToken(string subject, IEnumerable<string>? roles = null, TimeSpan? lifetime = null);
}

public sealed class JwtTokenService(IConfiguration configuration) : IJwtTokenService
{
    public string CreateAccessToken(string subject, IEnumerable<string>? roles = null, TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(subject))
            throw new ArgumentException("Subject is required.", nameof(subject));

        var signingKey = configuration["Authentication:JwtSigningKey"]
            ?? throw new InvalidOperationException("Configure Authentication:JwtSigningKey.");
        if (Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Authentication:JwtSigningKey must be at least 32 UTF-8 bytes.");

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject),
            new(ClaimTypes.NameIdentifier, subject),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        foreach (var role in roles ?? [])
            claims.Add(new Claim(ClaimTypes.Role, role));

        var issuer = configuration["Authentication:Issuer"];
        var audience = configuration["Authentication:Audience"];
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: string.IsNullOrWhiteSpace(issuer) ? null : issuer,
            audience: string.IsNullOrWhiteSpace(audience) ? null : audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromHours(1)),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
