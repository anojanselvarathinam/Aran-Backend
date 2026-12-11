using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Services;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Aran.Api.Infrastructure;

public sealed class AppsScriptEmailSender(
    HttpClient client,
    IOptions<AppsScriptOptions> options,
    TimeProvider clock,
    ILogger<AppsScriptEmailSender> logger) : IEmailSender
{
    public async Task SendEmailAsync(
        string recipientEmail, string subject, string messageBody,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out var url) ||
            !IsGoogleHttps(url, "script.google.com") ||
            !url.AbsolutePath.StartsWith("/macros/s/", StringComparison.Ordinal) ||
            !url.AbsolutePath.EndsWith("/exec", StringComparison.Ordinal) ||
            url.Query.Length != 0 || url.Fragment.Length != 0 ||
            settings.Secret.Length != 64 || !settings.Secret.All(Uri.IsHexDigit))
            throw new InvalidOperationException("Apps Script email configuration is missing or invalid.");

        if (string.IsNullOrWhiteSpace(recipientEmail) || recipientEmail.Length > 254 ||
            !MailboxAddress.TryParse(recipientEmail, out var mailbox) ||
            !string.Equals(mailbox.Address, recipientEmail, StringComparison.Ordinal) ||
            recipientEmail.Any(c => char.IsWhiteSpace(c) || c is ',' or ';' or '<' or '>') ||
            string.IsNullOrWhiteSpace(subject) || subject.Length > 200 ||
            subject.Any(c => c is '\r' or '\n') ||
            string.IsNullOrEmpty(messageBody) || messageBody.Length > 16000)
            throw new ArgumentException("Invalid email message.");

        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new { to = recipientEmail, subject, body = messageBody }));
        if (payload.Length > 150000)
            throw new ArgumentException("Email message is too large.");
        var canonical = string.Join(".", timestamp, nonce, payload);
        var signature = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(settings.Secret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();

        // Do not automatically retry: a timeout can occur after sending.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new { timestamp, nonce, payload, signature })
            };
            using var first = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (first.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
            {
                var redirect = first.Headers.Location;
                if (redirect is null || !IsGoogleHttps(redirect, "script.googleusercontent.com"))
                    throw new InvalidOperationException("Unexpected email relay redirect.");
                // Content Service uses a one-time response URL. Never forward the signed body.
                using var response = await client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                await RequireAcknowledgementAsync(response, deadline.Token);
            }
            else
            {
                await RequireAcknowledgementAsync(first, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            // Never log recipient, OTP, payload, signature, secret or response content.
            logger.LogWarning("Email relay failed. Error type: {ErrorType}", error.GetType().Name);
            throw new InvalidOperationException("Email delivery failed.");
        }
    }

    private static bool IsGoogleHttps(Uri uri, string host) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) &&
        uri.Port == 443 && uri.UserInfo.Length == 0;

    private static async Task RequireAcknowledgementAsync(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType,
                "application/json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected email relay response.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[4097];
        var count = await stream.ReadAtLeastAsync(buffer.AsMemory(), buffer.Length, false, token);
        if (count > 4096)
            throw new InvalidOperationException("Email relay response too large.");
        using var json = JsonDocument.Parse(buffer.AsMemory(0, count));
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("ok", out var ok) ||
            ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Email relay rejected the request.");
    }
}
