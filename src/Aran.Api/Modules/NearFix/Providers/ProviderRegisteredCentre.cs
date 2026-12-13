using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

/// <summary>
/// The service centre and radius a provider is discovered and booked by.
///
/// A provider's own stored centre wins. Providers approved before the registered district was
/// stored on the provider (an older approval) have no centre: for them the district declared on
/// their approved NearFix provider application is used, read-only, with the default radius. So every
/// approved provider is found in their own district without re-registering and without any data
/// being rewritten. A provider with neither stays without a centre and is not listed by location.
/// </summary>
public static class ProviderRegisteredCentre
{
    public readonly record struct Centre(double Latitude, double Longitude, int RadiusKm);

    /// <summary>The provider's own stored centre and radius, or null when none (or an invalid one) is stored.</summary>
    public static Centre? Stored(Provider provider)
    {
        if (provider.Latitude is not double lat || provider.Longitude is not double lon
            || !double.IsFinite(lat) || lat is < -90 or > 90 || !double.IsFinite(lon) || lon is < -180 or > 180)
            return null;
        // A stored centre without a valid radius is unconfigured coverage: it fails closed.
        return provider.ServiceRadiusKm is int radius and >= 1 and <= 100 ? new Centre(lat, lon, radius) : null;
    }

    /// <summary>The centre of a provider without a stored one, from their approved application's district.</summary>
    public static Centre? FromDistrict(Provider provider, string? district)
    {
        if (provider.Latitude is not null || provider.Longitude is not null) return null;
        if (!ProviderServiceAreaDefaults.TryGetCentre(district, out var lat, out var lon)) return null;
        var radius = provider.ServiceRadiusKm ?? ProviderServiceAreaDefaults.DefaultServiceRadiusKm;
        return radius is >= 1 and <= 100 ? new Centre(lat, lon, radius) : null;
    }

    public static async Task<Centre?> ResolveAsync(AranDbContext db, Provider provider, CancellationToken ct)
    {
        if (Stored(provider) is Centre stored) return stored;
        if (provider.Latitude is not null || provider.Longitude is not null) return null;
        return FromDistrict(provider, await ApprovedDistrictAsync(db, provider.UserId, ct));
    }

    /// <summary>The district on each user's latest approved NearFix provider application.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string?>> ApprovedDistrictsAsync(
        AranDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0) return new Dictionary<Guid, string?>();
        var rows = await db.RoleApplications.AsNoTracking()
            .Where(x => userIds.Contains(x.UserId) && x.Status == RoleApplicationStatus.Approved
                && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix")
            .Select(x => new { x.UserId, x.ServiceArea, x.CreatedAt })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.UserId)
            .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.CreatedAt).First().ServiceArea);
    }

    public static async Task<string?> ApprovedDistrictAsync(AranDbContext db, Guid userId, CancellationToken ct) =>
        (await ApprovedDistrictsAsync(db, [userId], ct)).GetValueOrDefault(userId);

    /// <summary>The district name of a provider's centre, never their coordinates.</summary>
    public static async Task<string?> DistrictAsync(AranDbContext db, Provider provider, CancellationToken ct) =>
        await ResolveAsync(db, provider, ct) is Centre centre
            ? ProviderServiceAreaDefaults.DistrictAt(centre.Latitude, centre.Longitude)
            : null;
}
