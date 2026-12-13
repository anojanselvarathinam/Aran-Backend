using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json.Serialization;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class SetServiceCoverageRequest
{
    [Required, Range(1, 100)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int? ServiceRadiusKm { get; init; }

    /// <summary>
    /// Optional. One of Sri Lanka's 25 districts: moves the registered service centre to that
    /// district, so a provider can correct the area chosen at registration without registering again.
    /// </summary>
    [MaxLength(64)]
    public string? ServiceArea { get; init; }
}

public sealed record ServiceCoverageResponse(Guid ProviderId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? ServiceRadiusKm)
{
    /// <summary>The registered service district, or null when no centre is registered. Coordinates are never returned.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? ServiceArea { get; init; }
}

public interface IProviderServiceCoverage
{
    Task<ServiceCoverageResponse> GetAsync(CancellationToken ct = default);
    Task<ServiceCoverageResponse> SetAsync(SetServiceCoverageRequest request, CancellationToken ct = default);
}

public sealed class ProviderServiceCoverage(AranDbContext db, NearFixServiceAccess access,
    TimeProvider clock) : IProviderServiceCoverage
{
    public async Task<ServiceCoverageResponse> GetAsync(CancellationToken ct = default)
    {
        var provider = await OwnedProviderAsync(ct);
        var centre = await ProviderRegisteredCentre.ResolveAsync(db, provider, ct);
        return new(provider.ProviderId, provider.ServiceRadiusKm ?? centre?.RadiusKm)
            { ServiceArea = centre is { } c ? ProviderServiceAreaDefaults.DistrictAt(c.Latitude, c.Longitude) : null };
    }

    public async Task<ServiceCoverageResponse> SetAsync(SetServiceCoverageRequest request, CancellationToken ct = default)
    {
        if (request.ServiceRadiusKm is null or < 1 or > 100)
            throw new ValidationException("Service radius must be an integer between 1 and 100 km.");
        string? district = null;
        if (request.ServiceArea is not null)
        {
            if (!ProviderServiceAreaDefaults.TryGetDistrictName(request.ServiceArea, out var name))
                throw new ValidationException("Service area must be one of Sri Lanka's 25 districts.");
            district = name;
        }

        // Keep eligibility and registered-coordinate checks in the same transaction as the update.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await OwnedProviderAsync(ct);
        if (district is not null && ProviderServiceAreaDefaults.TryGetCentre(district, out var chosenLat, out var chosenLon))
        {
            // The provider corrects their own registered district: the centre moves with it.
            provider.Latitude = chosenLat;
            provider.Longitude = chosenLon;
        }
        else if (provider.Latitude is null || provider.Longitude is null)
        {
            // Providers created before the registered district was applied have no centre yet;
            // derive it from the approved application's service area instead of failing the save.
            var applied = await db.RoleApplications.AsNoTracking()
                .Where(x => x.UserId == provider.UserId && x.Status == Aran.Api.Infrastructure.Persistence.Entities.RoleApplicationStatus.Approved
                    && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix")
                .OrderByDescending(x => x.CreatedAt).Select(x => x.ServiceArea).FirstOrDefaultAsync(ct);
            if (ProviderServiceAreaDefaults.TryGetCentre(applied, out var centreLat, out var centreLon))
            {
                provider.Latitude = centreLat;
                provider.Longitude = centreLon;
            }
        }
        if (provider.Latitude is not double latitude || !double.IsFinite(latitude) || latitude is < -90 or > 90
            || provider.Longitude is not double longitude || !double.IsFinite(longitude) || longitude is < -180 or > 180)
            throw new ServiceCatalogConflictException("Valid registered service coordinates are required.");

        var now = ServiceCatalog.Later(clock.GetUtcNow().UtcDateTime, provider.UpdatedAt);
        await db.Providers.Where(x => x.ProviderId == provider.ProviderId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Latitude, latitude)
                .SetProperty(x => x.Longitude, longitude)
                .SetProperty(x => x.ServiceRadiusKm, request.ServiceRadiusKm)
                .SetProperty(x => x.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return new(provider.ProviderId, request.ServiceRadiusKm)
            { ServiceArea = ProviderServiceAreaDefaults.DistrictAt(latitude, longitude) };
    }

    private async Task<Provider> OwnedProviderAsync(CancellationToken ct)
    {
        var userId = await access.RequireAsync(false, ct);
        return await db.Providers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId && x.IsActive, ct)
            ?? throw new UnauthorizedAccessException();
    }
}
