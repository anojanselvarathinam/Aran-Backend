using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.RescueLink.Sos;

/// <summary>
/// Numbers that may receive the SOS SMS through the server gateway when the phone
/// cannot send it from its SIM. Only these numbers are accepted, so the endpoint
/// cannot be used to text anyone else.
/// </summary>
public sealed class SosSmsFallbackOptions
{
    public const string SectionName = "RescueLink:Sos:SmsFallback";
    public List<string> Recipients { get; set; } = [];

    /// <summary>Most gateway SMS one account can request in <see cref="RateWindowMinutes"/>.</summary>
    public int MaxSmsPerWindow { get; set; } = 10;
    public int RateWindowMinutes { get; set; } = 10;
}

public sealed class SosSmsFallbackDto : IValidatableObject
{
    /// <summary>One id per SOS: the same id never sends twice to the same number.</summary>
    [Required] public Guid ClientSmsId { get; init; }
    [Required, MinLength(1), MaxLength(5)] public List<string> Recipients { get; init; } = [];
    [Required, StringLength(80)] public string EmergencyType { get; init; } = "";
    [StringLength(400)] public string? Details { get; init; }
    [StringLength(160)] public string? ReporterName { get; init; }
    [StringLength(30)] public string? ReporterPhone { get; init; }
    [Range(-90, 90)] public double? Latitude { get; init; }
    [Range(-180, 180)] public double? Longitude { get; init; }
    [Range(0, 100000)] public double? LocationAccuracyMeters { get; init; }
    public DateTimeOffset? LocationCapturedAtUtc { get; init; }
    public bool IsLastKnownLocation { get; init; }
    public DateTimeOffset? SentAtUtc { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ClientSmsId == Guid.Empty) yield return new ValidationResult("A non-empty clientSmsId is required.", [nameof(ClientSmsId)]);
        if (Latitude.HasValue != Longitude.HasValue) yield return new ValidationResult("Latitude and longitude must be provided together.");
        if (Latitude is double lat && !double.IsFinite(lat) || Longitude is double lng && !double.IsFinite(lng))
            yield return new ValidationResult("Location values must be finite.");
    }
}

/// <param name="Status">SubmittedToGateway, AlreadySubmitted, GatewayFailed, GatewayNotConfigured, RecipientNotAllowed or RateLimited.</param>
public sealed record SosSmsFallbackResult(string Recipient, string Status);

/// <summary>DeliveryConfirmed is always false: the gateway accepting an SMS does not confirm delivery or rescue.</summary>
public sealed record SosSmsFallbackResponse(IReadOnlyList<SosSmsFallbackResult> Results, bool DeliveryConfirmed);

/// <summary>
/// Remembers which (SOS, number) pairs the gateway already accepted, so a retry
/// never texts a number twice, and limits how many SMS one account can request.
/// Kept in memory for 24 hours (one API instance).
/// </summary>
public sealed class SosSmsFallbackService(IOptions<SosSmsFallbackOptions> options, TimeProvider clock)
{
    private static readonly TimeSpan Remember = TimeSpan.FromHours(24);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _submitted = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<DateTimeOffset>> _usage = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public async Task<SosSmsFallbackResponse> SendAsync(string ownerKey, SosSmsFallbackDto dto, ISosSmsSender sender, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        Prune(now);
        var allowed = options.Value.Recipients
            .Select(x => SosSmsFallbackFormat.Normalize(x))
            .Where(x => x is not null)
            .ToHashSet();
        var message = SosSmsFallbackFormat.BuildMessage(dto, now);
        var results = new List<SosSmsFallbackResult>();
        var gate = _locks.GetOrAdd($"{ownerKey}|{dto.ClientSmsId:N}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            foreach (var recipient in dto.Recipients.Distinct())
            {
                var phone = SosSmsFallbackFormat.Normalize(recipient);
                if (phone is null || !allowed.Contains(phone)) { results.Add(new(recipient, "RecipientNotAllowed")); continue; }
                var key = $"{ownerKey}|{dto.ClientSmsId:N}|{phone}";
                if (_submitted.ContainsKey(key)) { results.Add(new(recipient, "AlreadySubmitted")); continue; }
                if (!sender.IsConfigured) { results.Add(new(recipient, "GatewayNotConfigured")); continue; }
                if (!TryUse(ownerKey, now)) { results.Add(new(recipient, "RateLimited")); continue; }
                var accepted = await sender.SendAsync(phone, message, ct);
                if (accepted) _submitted[key] = now;
                results.Add(new(recipient, accepted ? "SubmittedToGateway" : "GatewayFailed"));
            }
        }
        finally
        {
            gate.Release();
        }
        return new(results, DeliveryConfirmed: false);
    }

    private bool TryUse(string ownerKey, DateTimeOffset now)
    {
        var window = TimeSpan.FromMinutes(Math.Max(1, options.Value.RateWindowMinutes));
        var queue = _usage.GetOrAdd(ownerKey, _ => new ConcurrentQueue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.TryPeek(out var first) && now - first > window) queue.TryDequeue(out _);
            if (queue.Count >= Math.Max(1, options.Value.MaxSmsPerWindow)) return false;
            queue.Enqueue(now);
            return true;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var entry in _submitted)
            if (now - entry.Value > Remember) _submitted.TryRemove(entry.Key, out _);
    }
}

public static class SosSmsFallbackFormat
{
    private static readonly TimeSpan SriLanka = TimeSpan.FromHours(5.5);

    /// <summary>Sri Lankan 07XXXXXXXX / 947XXXXXXXX / +947XXXXXXXX become +947XXXXXXXX; other valid numbers keep their digits.</summary>
    public static string? Normalize(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length == 9 && digits[0] == '7') digits = "94" + digits;
        if (digits.Length == 10 && digits.StartsWith('0')) digits = "94" + digits[1..];
        return digits.Length is >= 10 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }

    /// <summary>Same layout as the SMS the app sends from the phone's SIM.</summary>
    public static string BuildMessage(SosSmsFallbackDto dto, DateTimeOffset now)
    {
        var lines = new List<string> { "ARAN SOS - EMERGENCY HELP NEEDED", $"Type: {dto.EmergencyType.Trim()}" };
        var details = dto.Details?.Trim();
        if (!string.IsNullOrEmpty(details)) lines.Add($"Details: {(details.Length <= 160 ? details : details[..160] + "...")}");
        var name = dto.ReporterName?.Trim();
        var phone = dto.ReporterPhone?.Trim();
        if (!string.IsNullOrEmpty(name)) lines.Add($"Name: {name}");
        if (!string.IsNullOrEmpty(phone)) lines.Add($"Phone: {phone}");
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(phone)) lines.Add("Sender details: not available");
        if (dto.Latitude is double lat && dto.Longitude is double lng)
        {
            lines.Add($"Location: https://maps.google.com/?q={lat.ToString("F6", CultureInfo.InvariantCulture)},{lng.ToString("F6", CultureInfo.InvariantCulture)}");
            if (dto.LocationAccuracyMeters is double accuracy) lines.Add($"Accuracy: about {Math.Round(accuracy)} m");
            if (dto.IsLastKnownLocation)
                lines.Add(dto.LocationCapturedAtUtc is DateTimeOffset at
                    ? $"Last known location from {Format(at)} - may not be current."
                    : "Last known location - may not be current.");
        }
        else
        {
            lines.Add("Location: UNAVAILABLE - GPS could not be captured.");
        }
        var sentAt = dto.SentAtUtc is DateTimeOffset s && s <= now.AddMinutes(5) ? s : now;
        lines.Add($"Time: {Format(sentAt)}");
        lines.Add("Sent via ARAN SMS gateway");
        return string.Join('\n', lines);
    }

    private static string Format(DateTimeOffset time) =>
        time.ToOffset(SriLanka).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (UTC+05:30)";
}

/// <summary>
/// Server SMS gateway fallback for the User SOS and Volunteer SOS: used only for
/// numbers the phone could not text from its SIM (permission denied, restricted
/// or no SIM). Reuses the existing Twilio sender and its environment credentials.
/// </summary>
[ApiController, Route("api/rescuelink/sos/sms-fallback"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + ",Guest")]
public sealed class SosSmsFallbackController(SosSmsFallbackService fallback, ISosSmsSender sender) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Send(SosSmsFallbackDto dto, CancellationToken ct)
    {
        var userId = Guid.TryParse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && User.HasClaim(c => c.Type == "msid") ? id : (Guid?)null;
        var guestId = Guid.TryParse(User.FindFirstValue("guest_id"), out var g) ? g : (Guid?)null;
        var owner = userId?.ToString("D") ?? (guestId is Guid gid ? "guest:" + gid.ToString("D") : null);
        if (owner is null) return Unauthorized();
        return Ok(await fallback.SendAsync(owner, dto, sender, ct));
    }
}
