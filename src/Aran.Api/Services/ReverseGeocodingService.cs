using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Aran.Api.Services;

public sealed class ReverseGeocodingOptions
{
    public const string SectionName = "ReverseGeocoding";
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = "https://nominatim.openstreetmap.org";
    public string UserAgent { get; set; } = "Aran-Backend/1.0";
    public int TimeoutSeconds { get; set; } = 6;
}

/// <summary>A readable place for a coordinate, e.g. "Galle Road, Kollupitiya, Colombo".</summary>
public sealed record ReverseGeocodeResult(string Label, string? District);

public interface IReverseGeocodingService
{
    /// <summary>Returns null when the place cannot be resolved (disabled, provider down, invalid point).</summary>
    Task<ReverseGeocodeResult?> ReverseAsync(double latitude, double longitude, CancellationToken cancellationToken);
}

/// <summary>
/// Reverse geocoding through OpenStreetMap Nominatim. Results are cached per ~11 m cell and
/// outgoing calls are limited to one per second, as the public Nominatim usage policy requires.
/// </summary>
public sealed class NominatimReverseGeocodingService(HttpClient http, IOptions<ReverseGeocodingOptions> options,
    TimeProvider clock) : IReverseGeocodingService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (ReverseGeocodeResult? Result, DateTimeOffset Expires)> Cache = new();
    private static readonly SemaphoreSlim Throttle = new(1, 1);
    private static DateTimeOffset _lastCall = DateTimeOffset.MinValue;
    private readonly ReverseGeocodingOptions _options = options.Value;

    public async Task<ReverseGeocodeResult?> ReverseAsync(double latitude, double longitude,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180) return null;
        if (!_options.Enabled
            || !Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme != Uri.UriSchemeHttps
            || _options.TimeoutSeconds is < 1 or > 30) return null;

        var key = string.Create(CultureInfo.InvariantCulture, $"{latitude:F4},{longitude:F4}");
        var now = clock.GetUtcNow();
        lock (Gate)
        {
            if (Cache.Count > 5000)
                foreach (var expired in Cache.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray())
                    Cache.Remove(expired);
            if (Cache.TryGetValue(key, out var hit) && hit.Expires > now) return hit.Result;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        try
        {
            await Throttle.WaitAsync(timeout.Token);
            try
            {
                var wait = _lastCall + MinInterval - clock.GetUtcNow();
                if (wait > TimeSpan.Zero) await Task.Delay(wait, timeout.Token);
                _lastCall = clock.GetUtcNow();

                var url = new Uri(baseUri, string.Create(CultureInfo.InvariantCulture,
                    $"/reverse?format=jsonv2&lat={latitude:R}&lon={longitude:R}&zoom=18&addressdetails=1&accept-language=en"));
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token);
                if (!response.IsSuccessStatusCode) return null;

                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
                var result = Parse(document.RootElement);
                lock (Gate) Cache[key] = (result, clock.GetUtcNow().Add(CacheLifetime));
                return result;
            }
            finally
            {
                Throttle.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return null; }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Builds "street, area, town, district" from Nominatim's address parts, skipping repeats.</summary>
    internal static ReverseGeocodeResult? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("address", out var address)
            || address.ValueKind != JsonValueKind.Object) return null;

        string? Part(params string[] names)
        {
            foreach (var name in names)
                if (address.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                    return value.GetString()!.Trim();
            return null;
        }

        var district = Part("state_district", "county");
        if (district is not null && district.EndsWith(" District", StringComparison.OrdinalIgnoreCase))
            district = district[..^" District".Length].Trim();

        var parts = new List<string>();
        void Add(string? value)
        {
            if (value is null) return;
            if (parts.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase))) return;
            parts.Add(value);
        }

        Add(Part("road", "pedestrian", "footway", "amenity", "building"));
        Add(Part("neighbourhood", "suburb", "quarter", "hamlet"));
        Add(Part("city", "town", "village", "municipality", "city_district"));
        Add(district);

        if (parts.Count == 0)
        {
            var displayName = root.TryGetProperty("display_name", out var dn) && dn.ValueKind == JsonValueKind.String
                ? dn.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(displayName)) return null;
            parts.AddRange(displayName.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Take(3));
        }

        return new ReverseGeocodeResult(string.Join(", ", parts), district);
    }
}
