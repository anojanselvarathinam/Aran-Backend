using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Aran.Api.Services.ExternalLogin;

/// <summary>Settings bound from the "ExternalLogin" configuration section.</summary>
public sealed class ExternalLoginOptions
{
    public const string SectionName = "ExternalLogin";

    /// <summary>OAuth client IDs whose Google ID tokens are accepted (web, Android, iOS).</summary>
    public string[] GoogleClientIds { get; set; } = [];

    public string? FacebookAppId { get; set; }
    public string? FacebookAppSecret { get; set; }
}

/// <summary>A user identity proven by Google or Facebook.</summary>
public sealed record ExternalIdentity(
    string Provider,
    string ProviderUserId,
    string? Email,
    bool EmailVerified,
    string? DisplayName);

/// <summary>The provider is not set up on this server (missing client id / secret).</summary>
public sealed class ExternalLoginNotConfiguredException(string provider)
    : Exception($"{provider} sign-in is not configured.");

public interface IExternalIdentityVerifier
{
    /// <summary>"google" or "facebook".</summary>
    string Provider { get; }

    /// <summary>Returns the identity, or null when the token is invalid.</summary>
    Task<ExternalIdentity?> VerifyAsync(string token, CancellationToken ct);
}

/// <summary>
/// Validates Google sign-in tokens. An ID token (a JWT, used by Android/iOS) is checked against
/// Google's published signing keys. An access token (used by the web app) is checked with
/// Google's tokeninfo endpoint, which reports the client it was issued to.
/// </summary>
public sealed class GoogleIdTokenVerifier(HttpClient http, IOptions<ExternalLoginOptions> options)
    : IExternalIdentityVerifier
{
    private static readonly ConfigurationManager<OpenIdConnectConfiguration> Discovery = new(
        "https://accounts.google.com/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever(),
        new HttpDocumentRetriever { RequireHttps = true });

    public string Provider => "google";

    public async Task<ExternalIdentity?> VerifyAsync(string token, CancellationToken ct)
    {
        var audiences = options.Value.GoogleClientIds.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        if (audiences.Length == 0) throw new ExternalLoginNotConfiguredException("Google");

        // A JWT has two dots; Google access tokens ("ya29...") do not.
        if (token.Count(c => c == '.') != 2) return await VerifyAccessTokenAsync(token, audiences, ct);

        var config = await Discovery.GetConfigurationAsync(ct);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuers = ["accounts.google.com", "https://accounts.google.com"],
            ValidAudiences = audiences,
            IssuerSigningKeys = config.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        });
        if (!result.IsValid) return null;

        var claims = result.Claims;
        var subject = claims.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        if (string.IsNullOrWhiteSpace(subject)) return null;
        var email = claims.TryGetValue("email", out var e) ? e?.ToString() : null;
        var verified = claims.TryGetValue("email_verified", out var v)
            && (v is true || string.Equals(v?.ToString(), "true", StringComparison.OrdinalIgnoreCase));
        var name = claims.TryGetValue("name", out var n) ? n?.ToString() : null;
        return new ExternalIdentity("google", subject, email, verified, name);
    }

    private async Task<ExternalIdentity?> VerifyAccessTokenAsync(string token, string[] audiences, CancellationToken ct)
    {
        using var response = await http.GetAsync(
            $"https://oauth2.googleapis.com/tokeninfo?access_token={Uri.EscapeDataString(token)}", ct);
        if (!response.IsSuccessStatusCode) return null;
        var info = await response.Content.ReadFromJsonAsync<TokenInfo>(ct);
        if (info is null || string.IsNullOrWhiteSpace(info.Sub)) return null;
        // The token must have been issued to one of our own Google clients.
        if (!audiences.Contains(info.Aud ?? "", StringComparer.Ordinal)
            && !audiences.Contains(info.Azp ?? "", StringComparer.Ordinal)) return null;
        if (!int.TryParse(info.ExpiresIn, out var seconds) || seconds <= 0) return null;

        string? name = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
            request.Headers.Authorization = new("Bearer", token);
            using var profile = await http.SendAsync(request, ct);
            if (profile.IsSuccessStatusCode)
                name = (await profile.Content.ReadFromJsonAsync<UserInfo>(ct))?.Name;
        }
        catch (HttpRequestException) { /* the display name is optional */ }

        return new ExternalIdentity("google", info.Sub, info.Email,
            string.Equals(info.EmailVerified, "true", StringComparison.OrdinalIgnoreCase), name);
    }

    private sealed record UserInfo([property: JsonPropertyName("name")] string? Name);

    private sealed record TokenInfo(
        [property: JsonPropertyName("sub")] string? Sub,
        [property: JsonPropertyName("aud")] string? Aud,
        [property: JsonPropertyName("azp")] string? Azp,
        [property: JsonPropertyName("email")] string? Email,
        [property: JsonPropertyName("email_verified")] string? EmailVerified,
        [property: JsonPropertyName("expires_in")] string? ExpiresIn);
}

/// <summary>
/// Validates Facebook user access tokens with the Graph API debug_token call,
/// checking that the token was issued to this app.
/// </summary>
public sealed class FacebookAccessTokenVerifier(HttpClient http, IOptions<ExternalLoginOptions> options)
    : IExternalIdentityVerifier
{
    public string Provider => "facebook";

    public async Task<ExternalIdentity?> VerifyAsync(string token, CancellationToken ct)
    {
        var appId = options.Value.FacebookAppId;
        var secret = options.Value.FacebookAppSecret;
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(secret))
            throw new ExternalLoginNotConfiguredException("Facebook");

        var appToken = Uri.EscapeDataString($"{appId}|{secret}");
        var debug = await http.GetFromJsonAsync<DebugEnvelope>(
            $"https://graph.facebook.com/debug_token?input_token={Uri.EscapeDataString(token)}&access_token={appToken}", ct);
        var data = debug?.Data;
        if (data is null || !data.IsValid || data.AppId != appId || string.IsNullOrWhiteSpace(data.UserId))
            return null;

        var me = await http.GetFromJsonAsync<FacebookUser>(
            $"https://graph.facebook.com/me?fields=id,name,email&access_token={Uri.EscapeDataString(token)}", ct);
        if (me is null || me.Id != data.UserId) return null;

        // Facebook only returns an email the user has confirmed with Facebook.
        return new ExternalIdentity("facebook", me.Id, me.Email, !string.IsNullOrWhiteSpace(me.Email), me.Name);
    }

    private sealed record DebugEnvelope([property: JsonPropertyName("data")] DebugData? Data);

    private sealed record DebugData(
        [property: JsonPropertyName("is_valid")] bool IsValid,
        [property: JsonPropertyName("app_id")] string? AppId,
        [property: JsonPropertyName("user_id")] string? UserId);

    private sealed record FacebookUser(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("email")] string? Email);
}
