using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

/// <summary>
/// The services a provider offers to customers. A provider who has chosen services in My Services
/// (any registration row, even one later removed) offers exactly their active choices. A provider
/// who has never chosen offers, read-only, every bookable service of their approved categories:
/// active, in an active category, with an Admin labour charge. Nothing is written, so the
/// provider's first saved choice replaces this default.
/// </summary>
public static class ProviderOfferedServices
{
    public static async Task<IQueryable<ServiceCatalogEntry>> QueryAsync(
        AranDbContext db, Guid providerId, CancellationToken ct)
        => await db.ProviderServices.AnyAsync(x => x.ProviderId == providerId, ct)
            ? Chosen(db, providerId)
            : Default(db, providerId);

    public static async Task<bool> OffersAsync(AranDbContext db, Guid providerId, Guid serviceId, CancellationToken ct)
        => await (await QueryAsync(db, providerId, ct)).AnyAsync(x => x.ServiceId == serviceId, ct);

    /// <summary>The offered services of several providers at once, keyed by provider.</summary>
    public static async Task<Dictionary<Guid, ServiceCatalogEntry[]>> ForProvidersAsync(
        AranDbContext db, IReadOnlyCollection<Guid> providerIds, CancellationToken ct)
    {
        if (providerIds.Count == 0) return [];
        var chosers = (await db.ProviderServices.AsNoTracking().Where(x => providerIds.Contains(x.ProviderId))
            .Select(x => x.ProviderId).Distinct().ToArrayAsync(ct)).ToHashSet();
        var chosen = await db.ProviderServices.AsNoTracking()
            .Where(x => providerIds.Contains(x.ProviderId) && x.IsActive && x.Service.IsActive && x.Service.Category.IsActive)
            .Select(x => new { x.ProviderId, x.Service }).ToArrayAsync(ct);
        var others = providerIds.Where(x => !chosers.Contains(x)).ToArray();
        var categories = await db.ProviderCategories.AsNoTracking().Where(x => others.Contains(x.ProviderId))
            .Select(x => new { x.ProviderId, x.CategoryId }).ToArrayAsync(ct);
        var categoryIds = categories.Select(x => x.CategoryId).Distinct().ToArray();
        var bookable = await Bookable(db).Where(x => categoryIds.Contains(x.CategoryId)).AsNoTracking().ToArrayAsync(ct);
        var result = new Dictionary<Guid, ServiceCatalogEntry[]>();
        foreach (var id in providerIds.Distinct())
        {
            var services = chosers.Contains(id)
                ? chosen.Where(x => x.ProviderId == id).Select(x => x.Service)
                : bookable.Where(s => categories.Any(c => c.ProviderId == id && c.CategoryId == s.CategoryId));
            result[id] = services.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.ServiceId).ToArray();
        }
        return result;
    }

    private static IQueryable<ServiceCatalogEntry> Chosen(AranDbContext db, Guid providerId)
        => db.ProviderServices.Where(x => x.ProviderId == providerId && x.IsActive
                && x.Service.IsActive && x.Service.Category.IsActive)
            .Select(x => x.Service);

    private static IQueryable<ServiceCatalogEntry> Default(AranDbContext db, Guid providerId)
        => Bookable(db).Where(s => db.ProviderCategories.Any(c => c.ProviderId == providerId && c.CategoryId == s.CategoryId));

    private static IQueryable<ServiceCatalogEntry> Bookable(AranDbContext db)
        => db.Services.Where(s => s.IsActive && s.Category.IsActive
            && s.FixedLabourChargeLkr != null && s.LabourPriceVersionId != null);
}
