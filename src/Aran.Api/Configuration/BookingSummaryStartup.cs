using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Aran.Api.Configuration;

internal static class BookingSummaryStartup
{
    private const string EnabledKey = "NearFix:BookingSummary:Enabled";
    private const string IssuerKey = "Authentication:Jwt:Issuer";
    private const string AudienceKey = "Authentication:Jwt:Audience";
    private const string SigningKeySourceKey = "Authentication:Jwt:SigningKeySource";
    private const string SigningKeyPathKey = "Authentication:Jwt:SigningKeyPath";

    public static bool AddNearFixBookingSummary(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var enabledSetting = configuration[EnabledKey];
        if (enabledSetting is null)
            return false;

        if (!bool.TryParse(enabledSetting, out var enabled))
            throw new InvalidOperationException($"{EnabledKey} must be true or false.");
        if (!enabled)
            return false;

        builder.AddNearFixBookingAuthentication();
        return true;
    }

    internal static void AddNearFixBookingAuthentication(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var issuer = GetRequiredSetting(configuration, IssuerKey);
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) ||
            issuerUri.Scheme != Uri.UriSchemeHttps || !issuerUri.IsWellFormedOriginalString() ||
            string.IsNullOrEmpty(issuerUri.Host) || issuerUri.UserInfo.Length != 0 || issuerUri.Fragment.Length != 0)
            throw new InvalidOperationException($"{IssuerKey} must be an absolute HTTPS issuer URI.");

        var audience = GetRequiredSetting(configuration, AudienceKey);
        var keySource = GetRequiredSetting(configuration, SigningKeySourceKey);
        if (keySource != "RsaPublicKeyPemFile")
            throw new InvalidOperationException($"{SigningKeySourceKey} must specify RsaPublicKeyPemFile.");

        var signingKey = LoadRsaPublicKey(GetRequiredSetting(configuration, SigningKeyPathKey));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddTrustedJwtBearer(issuer, audience, [signingKey]);
        builder.Services.AddAuthorization();
        builder.Services.AddScoped<IBookingActorLookup, SqlServerBookingActorLookup>();
        builder.Services.AddScoped<BookingActorResolver>();
        builder.Services.AddScoped<JwtBookingActorResolver>();
    }

    private static string GetRequiredSetting(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{key} is required when booking summary is enabled.");

        return value;
    }

    private static RsaSecurityKey LoadRsaPublicKey(string path)
    {
        try
        {
            var pem = File.ReadAllText(path).AsSpan().Trim();
            if (PemEncoding.TryFind(pem, out var fields) &&
                fields.Location.GetOffsetAndLength(pem.Length) == (0, pem.Length) &&
                (pem[fields.Label].SequenceEqual("PUBLIC KEY") || pem[fields.Label].SequenceEqual("RSA PUBLIC KEY")))
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                if (rsa.KeySize >= 2048)
                    return new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: false));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or CryptographicException or System.Security.SecurityException)
        {
            // File and crypto errors may contain configuration values. Report only the required setting.
        }

        throw new InvalidOperationException($"{SigningKeyPathKey} must identify a readable RSA public PEM key of at least 2048 bits.");
    }
}
