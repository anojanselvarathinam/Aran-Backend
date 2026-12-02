using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Aran.UnitTests.Security;

public class JwtTokenServiceTests
{
    private static readonly string SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static RescueLinkTestTokenIssuer CreateIssuer()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "aran-local",
            ["Jwt:Audience"] = "aran-api",
            ["Jwt:SigningKey"] = SigningKey
        }).Build();
        return new RescueLinkTestTokenIssuer(config);
    }

    [Fact]
    public void CreateAccessToken_IncludesSubjectAndAdminRole_AndValidates()
    {
        var subject = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var session = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var token = CreateIssuer().CreateAccessToken(subject, ["admin"], session);

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(SigningKey)),
            ValidateIssuer = true,
            ValidIssuer = "aran-local",
            ValidateAudience = true,
            ValidAudience = "aran-api",
            ValidateLifetime = true,
            RoleClaimType = "role",
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        var principal = handler.ValidateToken(token, parameters, out _);
        Assert.Equal(subject.ToString("D"), principal.FindFirst("sub")?.Value);
        Assert.True(principal.IsInRole("admin"));
        Assert.Equal(session.ToString("D"), principal.FindFirst("sid")?.Value);
    }

    [Fact]
    public void CreateAccessToken_UserToken_HasNoAdminRole()
    {
        var subject = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var token = CreateIssuer().CreateAccessToken(subject);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == "role" && c.Value == "admin");
        Assert.Contains(jwt.Claims, c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == subject.ToString("D"));
    }
}
