using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Aran.Api.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Aran.UnitTests.Security;

public class JwtTokenServiceTests
{
    private const string SigningKey = "local-dev-only-signing-key-32b-min!!";

    private static JwtTokenService CreateService(bool withIssuerAudience = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["Authentication:JwtSigningKey"] = SigningKey
        };
        if (withIssuerAudience)
        {
            values["Authentication:Issuer"] = "aran-local";
            values["Authentication:Audience"] = "aran-api";
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new JwtTokenService(config);
    }

    [Fact]
    public void CreateAccessToken_IncludesSubjectAndAdminRole_AndValidates()
    {
        var service = CreateService();
        var token = service.CreateAccessToken("admin-1", ["Admin"]);

        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            ValidateIssuer = true,
            ValidIssuer = "aran-local",
            ValidateAudience = true,
            ValidAudience = "aran-api",
            ValidateLifetime = true,
            RoleClaimType = ClaimTypes.Role,
            NameClaimType = ClaimTypes.NameIdentifier,
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        var principal = new JwtSecurityTokenHandler().ValidateToken(token, parameters, out _);
        Assert.Equal("admin-1", principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.True(principal.IsInRole("Admin"));
    }

    [Fact]
    public void CreateAccessToken_UserToken_HasNoAdminRole()
    {
        var token = CreateService().CreateAccessToken("user-9");
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == ClaimTypes.Role && c.Value == "Admin");
        Assert.Contains(jwt.Claims, c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == "user-9");
    }
}
