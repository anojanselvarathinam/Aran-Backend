namespace Aran.Api.Modules.NearFix.Providers;

/// <summary>
/// Turns the service-area district chosen at provider registration into the registered service
/// centre that booking eligibility needs. Without coordinates and a radius, no customer can book
/// the provider, and the app has no other screen that sets the centre.
/// </summary>
public static class ProviderServiceAreaDefaults
{
    /// <summary>Default coverage; matches the upper bound of the in-app Service Area slider (1–30 km).</summary>
    public const int DefaultServiceRadiusKm = 30;

    // District administrative centres (the same 25 districts the registration dropdown offers).
    private static readonly Dictionary<string, (double Latitude, double Longitude)> Centres =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Ampara"] = (7.2975, 81.6820), ["Anuradhapura"] = (8.3114, 80.4037),
            ["Badulla"] = (6.9934, 81.0550), ["Batticaloa"] = (7.7310, 81.6747),
            ["Colombo"] = (6.9271, 79.8612), ["Galle"] = (6.0535, 80.2210),
            ["Gampaha"] = (7.0873, 79.9990), ["Hambantota"] = (6.1241, 81.1185),
            ["Jaffna"] = (9.6615, 80.0255), ["Kalutara"] = (6.5854, 79.9607),
            ["Kandy"] = (7.2906, 80.6337), ["Kegalle"] = (7.2513, 80.3464),
            ["Kilinochchi"] = (9.3803, 80.3770), ["Kurunegala"] = (7.4863, 80.3647),
            ["Mannar"] = (8.9810, 79.9044), ["Matale"] = (7.4675, 80.6234),
            ["Matara"] = (5.9549, 80.5550), ["Monaragala"] = (6.8728, 81.3507),
            ["Mullaitivu"] = (9.2671, 80.8142), ["Nuwara Eliya"] = (6.9497, 80.7891),
            ["Polonnaruwa"] = (7.9403, 81.0188), ["Puttalam"] = (8.0362, 79.8283),
            ["Ratnapura"] = (6.6828, 80.3992), ["Trincomalee"] = (8.5874, 81.2152),
            ["Vavuniya"] = (8.7514, 80.4971),
        };

    public static bool TryGetCentre(string? district, out double latitude, out double longitude)
    {
        latitude = longitude = 0;
        if (string.IsNullOrWhiteSpace(district) || !Centres.TryGetValue(district.Trim(), out var centre)) return false;
        (latitude, longitude) = centre;
        return true;
    }

    /// <summary>The canonical spelling of one of the 25 districts, e.g. " badulla" gives "Badulla".</summary>
    public static bool TryGetDistrictName(string? district, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(district)) return false;
        var trimmed = district.Trim();
        foreach (var key in Centres.Keys)
        {
            if (!string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase)) continue;
            name = key;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The district whose centre is the registered service centre, or null when there is none.
    /// A centre is only ever set from a district, so this names it without exposing coordinates.
    /// </summary>
    public static string? DistrictAt(double? latitude, double? longitude)
    {
        if (latitude is not double lat || longitude is not double lon) return null;
        foreach (var (name, centre) in Centres)
            if (Math.Abs(centre.Latitude - lat) < 1e-6 && Math.Abs(centre.Longitude - lon) < 1e-6) return name;
        return null;
    }

    /// <summary>Fills a missing centre and radius from the registered district; explicit values win.</summary>
    public static void Apply(Provider provider, string? district)
    {
        if ((provider.Latitude is null || provider.Longitude is null) && TryGetCentre(district, out var lat, out var lon))
        {
            provider.Latitude = lat;
            provider.Longitude = lon;
        }
        if (provider.ServiceRadiusKm is null && provider.Latitude is not null && provider.Longitude is not null)
            provider.ServiceRadiusKm = DefaultServiceRadiusKm;
    }
}
