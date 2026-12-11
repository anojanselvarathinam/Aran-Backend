using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Aran.UnitTests;

public sealed class AppsScriptEmailSenderTests
{
    // Test-only fixture, never use as a deployment secret.
    private const string Secret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Url = "https://script.google.com/macros/s/test-deployment/exec";
    private static AppsScriptEmailSender Sender(HttpClient client, string url = Url) =>
        new(client, Options.Create(new AppsScriptOptions { Url = url, Secret = Secret }),
            TimeProvider.System, NullLogger<AppsScriptEmailSender>.Instance);

    [Fact]
    public async Task SignsMessageAndReadsGoogleRedirectUsingGetOnly()
    {
        string? nonce = null;
        var handler = new Stub(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal(Url, request.RequestUri!.AbsoluteUri);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var root = json.RootElement;
                var timestamp = root.GetProperty("timestamp").GetString();
                nonce = root.GetProperty("nonce").GetString();
                var payload = root.GetProperty("payload").GetString()!;
                var expected = Convert.ToHexString(HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(Secret),
                    Encoding.UTF8.GetBytes(timestamp + "." + nonce + "." + payload))).ToLowerInvariant();
                Assert.Equal(expected, root.GetProperty("signature").GetString());
                using var message = JsonDocument.Parse(Convert.FromBase64String(payload));
                Assert.Equal("user@example.com", message.RootElement.GetProperty("to").GetString());
                Assert.Equal("OTP 123456", message.RootElement.GetProperty("body").GetString());
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://script.googleusercontent.com/macros/echo?test=1");
                return redirect;
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("script.googleusercontent.com", request.RequestUri!.Host);
            return JsonResponse("{\"ok\":true}");
        });
        using var client = new HttpClient(handler);
        await Sender(client).SendEmailAsync("user@example.com", "Verification", "OTP 123456", default);
        Assert.NotNull(nonce);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("{\"ok\":false}")]
    [InlineData("{\"status\":\"success\"}")]
    [InlineData("not JSON")]
    public async Task RejectsMissingOrNegativeAcknowledgement(string response)
    {
        var handler = new Stub((_, _) => Task.FromResult(JsonResponse(response)));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Sender(client).SendEmailAsync("user@example.com", "Verification", "OTP", default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task NeverFollowsUntrustedRedirect()
    {
        var handler = new Stub((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://example.com/redirect");
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Sender(client).SendEmailAsync("user@example.com", "Verification", "OTP", default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RejectsInvalidRelayUrlBeforeNetworkCall()
    {
        var handler = new Stub((_, _) => Task.FromResult(JsonResponse("{\"ok\":true}")));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Sender(client, "https://example.com/macros/s/test/exec")
                .SendEmailAsync("user@example.com", "Verification", "OTP", default));
        Assert.Equal(0, handler.Calls);
    }

    private static HttpResponseMessage JsonResponse(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return send(request, token);
        }
    }
}
