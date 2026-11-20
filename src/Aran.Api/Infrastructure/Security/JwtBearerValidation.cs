using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace Aran.Api.Infrastructure.Security;

internal sealed record ValidatedJwtIdentity(string Issuer, string Subject);

internal sealed class NoStoreBearerChallenge { }

internal static class JwtBearerValidation
{
    /// <summary>
    /// Registers bearer validation for an explicitly trusted issuer and API audience.
    /// Supply signing keys from a trusted server-side source. Keys are captured at registration.
    /// </summary>
    public static AuthenticationBuilder AddTrustedJwtBearer(
        this AuthenticationBuilder authentication,
        string issuer,
        string audience,
        IEnumerable<SecurityKey> trustedSigningKeys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentNullException.ThrowIfNull(trustedSigningKeys);
        var signingKeys = trustedSigningKeys.ToArray();
        if (signingKeys.Length == 0 || signingKeys.Any(key => key is null))
            throw new ArgumentException("At least one trusted signing key is required.", nameof(trustedSigningKeys));

        return authentication.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            // Use only configured keys. No authority or metadata endpoint is needed.
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = signingKeys,
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                RequireAudience = true,
                ValidAudience = audience,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            };
            options.Events = new JwtBearerEvents
            {
                OnChallenge = context =>
                {
                    if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<NoStoreBearerChallenge>() is not null)
                        context.Response.Headers.CacheControl = "no-store";

                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    var subjects = context.Principal?.Claims
                        .Where(claim => claim.Type == JwtRegisteredClaimNames.Sub)
                        .ToArray();
                    if (subjects is not [var subject] || subject.ValueType != ClaimValueTypes.String ||
                        string.IsNullOrWhiteSpace(subject.Value))
                        context.Fail("A single nonblank subject is required.");
                    else
                        context.Properties.SetParameter(nameof(ValidatedJwtIdentity),
                            new ValidatedJwtIdentity(context.SecurityToken.Issuer, subject.Value));

                    return Task.CompletedTask;
                }
            };
        });
    }
}
