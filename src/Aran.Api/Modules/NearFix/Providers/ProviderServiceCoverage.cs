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
}

public sealed record ServiceCoverageResponse(Guid ProviderId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? ServiceRadiusKm);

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
        return new(provider.ProviderId, provider.ServiceRadiusKm);
    }

    public async Task<ServiceCoverageResponse> SetAsync(SetServiceCoverageRequest request, CancellationToken ct = default)
    {
        if (request.ServiceRadiusKm is null or < 1 or > 100)
            throw new ValidationException("Service radius must be an integer between 1 and 100 km.");

        // Keep eligibility and registered-coordinate checks in the same transaction as the update.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await OwnedProviderAsync(ct);
        if (provider.Latitude is not double latitude || !double.IsFinite(latitude) || latitude is < -90 or > 90
            || provider.Longitude is not double longitude || !double.IsFinite(longitude) || longitude is < -180 or > 180)
            throw new ServiceCatalogConflictException("Valid registered service coordinates are required.");

        var now = ServiceCatalog.Later(clock.GetUtcNow().UtcDateTime, provider.UpdatedAt);
        await db.Providers.Where(x => x.ProviderId == provider.ProviderId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.ServiceRadiusKm, request.ServiceRadiusKm)
                .SetProperty(x => x.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return new(provider.ProviderId, request.ServiceRadiusKm);
    }

    private async Task<Provider> OwnedProviderAsync(CancellationToken ct)
    {
        var userId = await access.RequireAsync(false, ct);
        return await db.Providers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId && x.IsActive, ct)
            ?? throw new UnauthorizedAccessException();
    }
}
