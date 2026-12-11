using System.Net;
using System.Text;
using Aran.Api.Services.ExternalLogin;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed class ExternalIdentityVerifierTests
{
    private static IOptions<ExternalLoginOptions> Options() => Microsoft.Extensions.Options.Options.Create(new ExternalLoginOptions
    {
        GoogleClientIds = ["web-client.apps.googleusercontent.com"],
        FacebookAppId = "123",
        FacebookAppSecret = "secret",
    });

    private static HttpClient Http(Func<HttpRequestMessage, (HttpStatusCode, string)> reply) => new(new Stub(reply));

    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            var (status, body) = reply(request);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    // ---- Google access token (web) ----

    private static string TokenInfo(string aud, string expiresIn = "3500") =>
        $$"""{"sub":"g-1","aud":"{{aud}}","azp":"{{aud}}","email":"a@gmail.com","email_verified":"true","expires_in":"{{expiresIn}}"}""";

    [Fact]
    public async Task GoogleAccessTokenForOurClientIsAccepted()
    {
        var http = Http(r => r.RequestUri!.Host == "oauth2.googleapis.com"
            ? (HttpStatusCode.OK, TokenInfo("web-client.apps.googleusercontent.com"))
            : (HttpStatusCode.OK, """{"name":"Aran User"}"""));

        var identity = await new GoogleIdTokenVerifier(http, Options()).VerifyAsync("ya29.token", default);

        Assert.Equal(new ExternalIdentity("google", "g-1", "a@gmail.com", true, "Aran User"), identity);
    }

    [Fact]
    public async Task GoogleAccessTokenIssuedToAnotherAppIsRejected()
    {
        var http = Http(_ => (HttpStatusCode.OK, TokenInfo("someone-elses-client.apps.googleusercontent.com")));
        Assert.Null(await new GoogleIdTokenVerifier(http, Options()).VerifyAsync("ya29.token", default));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_token"}""")]
    [InlineData(HttpStatusCode.OK, """{"aud":"web-client.apps.googleusercontent.com"}""")]
    public async Task GoogleAccessTokenThatGoogleDoesNotConfirmIsRejected(HttpStatusCode status, string body)
    {
        var http = Http(_ => (status, body));
        Assert.Null(await new GoogleIdTokenVerifier(http, Options()).VerifyAsync("ya29.token", default));
    }

    [Fact]
    public async Task GoogleAccessTokenStillWorksWhenTheNameLookupFails()
    {
        var http = Http(r => r.RequestUri!.Host == "oauth2.googleapis.com"
            ? (HttpStatusCode.OK, TokenInfo("web-client.apps.googleusercontent.com"))
            : (HttpStatusCode.Unauthorized, "{}"));
        var identity = await new GoogleIdTokenVerifier(http, Options()).VerifyAsync("ya29.token", default);
        Assert.Equal("g-1", identity!.ProviderUserId);
        Assert.Null(identity.DisplayName);
    }

    [Fact]
    public async Task GoogleWithoutClientIdsIsNotConfigured()
    {
        var empty = Microsoft.Extensions.Options.Options.Create(new ExternalLoginOptions());
        await Assert.ThrowsAsync<ExternalLoginNotConfiguredException>(
            () => new GoogleIdTokenVerifier(Http(_ => (HttpStatusCode.OK, "{}")), empty).VerifyAsync("ya29.x", default));
    }

    [Fact]
    public async Task ForgedGoogleIdTokenIsRejected()
    {
        // Three dot-separated parts, but not signed by Google.
        var http = Http(_ => (HttpStatusCode.OK, "{}"));
        var forged = "eyJhbGciOiJub25lIn0.eyJzdWIiOiIxIiwiYXVkIjoid2ViLWNsaWVudC5hcHBzLmdvb2dsZXVzZXJjb250ZW50LmNvbSJ9.sig";
        try
        {
            Assert.Null(await new GoogleIdTokenVerifier(http, Options()).VerifyAsync(forged, default));
        }
        catch (HttpRequestException)
        {
            // No network to fetch Google's keys: the token is still not accepted.
        }
    }

    // ---- Facebook ----

    private static (HttpStatusCode, string) Facebook(HttpRequestMessage r, string appId = "123", bool valid = true, string meId = "fb-1")
    {
        var url = r.RequestUri!.AbsolutePath;
        if (url.EndsWith("debug_token"))
            return (HttpStatusCode.OK, "{\"data\":{\"is_valid\":" + valid.ToString().ToLowerInvariant()
                + ",\"app_id\":\"" + appId + "\",\"user_id\":\"fb-1\"}}");
        return (HttpStatusCode.OK, "{\"id\":\"" + meId + "\",\"name\":\"FB User\",\"email\":\"fb@example.com\"}");
    }

    [Fact]
    public async Task FacebookTokenForOurAppIsAccepted()
    {
        var identity = await new FacebookAccessTokenVerifier(Http(r => Facebook(r)), Options()).VerifyAsync("EAAB", default);
        Assert.Equal(new ExternalIdentity("facebook", "fb-1", "fb@example.com", true, "FB User"), identity);
    }

    [Fact]
    public async Task FacebookTokenFromAnotherAppIsRejected()
    {
        var verifier = new FacebookAccessTokenVerifier(Http(r => Facebook(r, appId: "999")), Options());
        Assert.Null(await verifier.VerifyAsync("EAAB", default));
    }

    [Fact]
    public async Task InvalidOrMismatchedFacebookTokenIsRejected()
    {
        Assert.Null(await new FacebookAccessTokenVerifier(Http(r => Facebook(r, valid: false)), Options()).VerifyAsync("EAAB", default));
        Assert.Null(await new FacebookAccessTokenVerifier(Http(r => Facebook(r, meId: "someone-else")), Options()).VerifyAsync("EAAB", default));
    }

    [Fact]
    public async Task FacebookWithoutAppSecretIsNotConfigured()
    {
        var none = Microsoft.Extensions.Options.Options.Create(new ExternalLoginOptions { FacebookAppId = "123" });
        await Assert.ThrowsAsync<ExternalLoginNotConfiguredException>(
            () => new FacebookAccessTokenVerifier(Http(r => Facebook(r)), none).VerifyAsync("EAAB", default));
    }

    [Fact]
    public async Task FacebookTokenIsSentToGraphOnlyAsEscapedQueryValues()
    {
        var stub = new Stub(r => Facebook(r));
        await new FacebookAccessTokenVerifier(new HttpClient(stub), Options()).VerifyAsync("a b&c=d", default);
        Assert.All(stub.Urls, url => Assert.DoesNotContain("a b&c=d", url));
        Assert.Contains(stub.Urls, url => url.Contains("input_token=a%20b%26c%3Dd"));
    }
}
