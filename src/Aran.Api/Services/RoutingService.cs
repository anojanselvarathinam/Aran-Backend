using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Aran.Api.Services;

public sealed class RoutingOptions
{
    public const string SectionName = "Routing";
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "https://api.heigit.org";
    public string? ApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 10;
    public int DailyQuota { get; set; } = 1800;
    public int PerMinuteQuota { get; set; } = 35;
}

public sealed record RoutePoint(double Latitude, double Longitude);
public sealed record NavigationInstruction(string? Instruction, double DistanceMetres, double DurationSeconds,
    string? Name, string? Type, string? Modifier);
public sealed record RoutingResult(bool Available, string Provider, string Status, string? FailureCode,
    RoutePoint? Origin, RoutePoint? Destination, double? DistanceMetres, double? DistanceKilometres,
    double? DurationSeconds, JsonElement? Geometry, IReadOnlyList<NavigationInstruction> Instructions,
    DateTime CalculatedAtUtc);

public interface IRoutingService
{
    Task<RoutingResult> GetRouteAsync(RoutePoint origin, RoutePoint destination, string? userKey,
        CancellationToken cancellationToken);
}

public sealed class OpenRouteServiceClient(HttpClient http, IOptions<RoutingOptions> options,
    TimeProvider clock) : IRoutingService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (RoutingResult Result, DateTimeOffset Expires)> Cache = new();
    private static readonly Dictionary<string, Queue<DateTimeOffset>> UserMinuteCalls = new();
    private static readonly Queue<DateTimeOffset> MinuteCalls = new();
    private static readonly Queue<DateOnly> DayCalls = new();
    private readonly RoutingOptions _options = options.Value;

    public async Task<RoutingResult> GetRouteAsync(RoutePoint origin, RoutePoint destination,
        string? userKey, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var timestamp = now.UtcDateTime;
        if (!Valid(origin) || !Valid(destination)) return Failure("invalid_coordinates", timestamp);
        if (!_options.Enabled) return Failure("routing_disabled", timestamp);
        if (string.IsNullOrWhiteSpace(_options.ApiKey)) return Failure("credentials_missing", timestamp);
        if (!Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme != Uri.UriSchemeHttps || _options.TimeoutSeconds is < 1 or > 60
            || _options.DailyQuota is < 1 or > 2000 || _options.PerMinuteQuota is < 1 or > 40)
            return Failure("configuration_invalid", timestamp);

        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{origin.Latitude:R},{origin.Longitude:R}:{destination.Latitude:R},{destination.Longitude:R}")));
        lock (Gate)
        {
            foreach (var expired in Cache.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) Cache.Remove(expired);
            if (Cache.TryGetValue(cacheKey, out var hit)) return hit.Result;
            if (string.IsNullOrWhiteSpace(userKey)) return Failure("user_limit", timestamp);
            if (!TakeQuota(now, userKey)) return Failure("quota_exhausted", timestamp);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                new Uri(baseUri, "/openrouteservice/v2/directions/driving-car/geojson"));
            request.Headers.TryAddWithoutValidation("Authorization", _options.ApiKey);
            request.Content = JsonContent.Create(new { coordinates = new[] {
                new[] { origin.Longitude, origin.Latitude }, new[] { destination.Longitude, destination.Latitude } },
                instructions = true, instructions_format = "text" });
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return Failure(response.StatusCode == System.Net.HttpStatusCode.TooManyRequests ? "provider_rate_limited" :
                    response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                        ? "provider_auth_failed" : response.StatusCode == System.Net.HttpStatusCode.BadRequest
                            ? "route_not_found" : "provider_unavailable", timestamp);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            if (!TryParse(document.RootElement, origin, destination, timestamp, out var result))
                return Failure("invalid_route_response", timestamp);
            lock (Gate) Cache[cacheKey] = (result, now.Add(CacheLifetime));
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return Failure("timeout", timestamp); }
        catch (HttpRequestException) { return Failure("network_error", timestamp); }
        catch (JsonException) { return Failure("invalid_route_response", timestamp); }
    }

    private bool TakeQuota(DateTimeOffset now, string user)
    {
        while (MinuteCalls.Count > 0 && now - MinuteCalls.Peek() >= TimeSpan.FromMinutes(1)) MinuteCalls.Dequeue();
        while (DayCalls.Count > 0 && DateOnly.FromDateTime(now.UtcDateTime) > DayCalls.Peek()) DayCalls.Dequeue();
        if (!UserMinuteCalls.TryGetValue(user, out var userQueue)) UserMinuteCalls[user] = userQueue = new();
        while (userQueue.Count > 0 && now - userQueue.Peek() >= TimeSpan.FromMinutes(1)) userQueue.Dequeue();
        if (MinuteCalls.Count >= _options.PerMinuteQuota || DayCalls.Count >= _options.DailyQuota || userQueue.Count >= 5) return false;
        MinuteCalls.Enqueue(now); DayCalls.Enqueue(DateOnly.FromDateTime(now.UtcDateTime)); userQueue.Enqueue(now); return true;
    }

    private static bool TryParse(JsonElement root, RoutePoint origin, RoutePoint destination, DateTime at,
        out RoutingResult result)
    {
        result = Failure("invalid_route_response", at);
        if (!root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array
            || features.GetArrayLength() == 0) return false;
        var feature = features[0];
        if (!feature.TryGetProperty("properties", out var props) || !props.TryGetProperty("summary", out var summary)
            || !Number(summary, "distance", out var metres) || metres < 0
            || !Number(summary, "duration", out var duration) || duration < 0
            || !feature.TryGetProperty("geometry", out var geometry)
            || !geometry.TryGetProperty("coordinates", out var coords) || coords.ValueKind != JsonValueKind.Array
            || coords.GetArrayLength() < 2) return false;
        foreach (var point in coords.EnumerateArray())
            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 2
                || !point[0].TryGetDouble(out var lon) || !point[1].TryGetDouble(out var lat)
                || lon is < -180 or > 180 || lat is < -90 or > 90) return false;
        var instructions = new List<NavigationInstruction>();
        if (props.TryGetProperty("segments", out var segments) && segments.ValueKind == JsonValueKind.Array)
            foreach (var segment in segments.EnumerateArray())
                if (segment.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                    foreach (var step in steps.EnumerateArray())
                    {
                        Number(step, "distance", out var d); Number(step, "duration", out var t);
                        instructions.Add(new(step.TryGetProperty("instruction", out var i) ? i.GetString() : null,
                            d, t, step.TryGetProperty("name", out var n) ? n.GetString() : null,
                            step.TryGetProperty("type", out var ty) ? ty.ToString() : null,
                            step.TryGetProperty("maneuver", out var m) && m.TryGetProperty("modifier", out var mod) ? mod.GetString() : null));
                    }
        result = new(true, "OpenRouteService", "available", null, origin, destination, metres,
            metres / 1000d, duration, geometry.Clone(), instructions, at);
        return true;
    }
    private static bool Number(JsonElement element, string name, out double value)
    {
        value = 0;
        return element.TryGetProperty(name, out var n) && n.TryGetDouble(out value) && double.IsFinite(value);
    }
    private static bool Valid(RoutePoint p) => double.IsFinite(p.Latitude) && p.Latitude is >= -90 and <= 90
        && double.IsFinite(p.Longitude) && p.Longitude is >= -180 and <= 180;
    private static RoutingResult Failure(string code, DateTime at) => new(false, "OpenRouteService", "unavailable",
        code, null, null, null, null, null, null, Array.Empty<NavigationInstruction>(), at);
}
