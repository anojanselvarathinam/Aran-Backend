using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.RescueLink.Sos;

/// <summary>Twilio credentials. When any value is missing, server-side SOS SMS is skipped.</summary>
public sealed class TwilioSmsOptions
{
    public const string SectionName = "Twilio";
    public string? AccountSid { get; set; }
    public string? AuthToken { get; set; }
    public string? FromNumber { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(AccountSid)
        && !string.IsNullOrWhiteSpace(AuthToken)
        && !string.IsNullOrWhiteSpace(FromNumber);
}

public interface ISosSmsSender
{
    bool IsConfigured { get; }
    Task<bool> SendAsync(string toPhone, string message, CancellationToken ct);
}

/// <summary>Sends SOS SMS through the Twilio REST API.</summary>
public sealed class TwilioSosSmsSender(HttpClient http, IOptions<TwilioSmsOptions> options, ILogger<TwilioSosSmsSender> logger) : ISosSmsSender
{
    public bool IsConfigured => options.Value.IsConfigured;

    public async Task<bool> SendAsync(string toPhone, string message, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.IsConfigured) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(o.AccountSid!)}/Messages.json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.ASCII.GetBytes($"{o.AccountSid}:{o.AuthToken}")));
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["To"] = toPhone,
                ["From"] = o.FromNumber!,
                ["Body"] = message
            });
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return true;
            var body = await response.Content.ReadAsStringAsync(ct);
            logger.LogWarning("Twilio SOS SMS failed with {Status}: {Body}", (int)response.StatusCode, body);
            return false;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(error, "Twilio SOS SMS request failed.");
            return false;
        }
    }

    public static string BuildMessage(SosRequest request)
    {
        var lines = new List<string> { "ARAN SOS - Emergency help needed!" };
        if (!string.IsNullOrWhiteSpace(request.EmergencyCategory)) lines.Add($"Type: {request.EmergencyCategory}");
        if (!string.IsNullOrWhiteSpace(request.AffectedPersonName)) lines.Add($"Person: {request.AffectedPersonName}");
        if (!string.IsNullOrWhiteSpace(request.ReporterPhone)) lines.Add($"Phone: {request.ReporterPhone}");
        if (request.Latitude is double lat && request.Longitude is double lng)
        {
            var la = lat.ToString("F6", CultureInfo.InvariantCulture);
            var lo = lng.ToString("F6", CultureInfo.InvariantCulture);
            lines.Add($"Location: https://maps.google.com/?q={la},{lo}");
        }
        if (!string.IsNullOrWhiteSpace(request.LocationDescription)) lines.Add($"Place: {request.LocationDescription}");
        if (!string.IsNullOrWhiteSpace(request.NearbyLandmark)) lines.Add($"Landmark: {request.NearbyLandmark}");
        if (!string.IsNullOrWhiteSpace(request.Description)) lines.Add($"Details: {Truncate(request.Description, 160)}");
        lines.Add($"Ref: {request.Id.ToString("D")[..8]}");
        return string.Join('\n', lines);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
