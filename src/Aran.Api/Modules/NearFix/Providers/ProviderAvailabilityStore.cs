using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderAvailabilityStore(AranDbContext db)
{
    public async Task<bool> IsWithinScheduleAsync(Guid providerId, DateTimeOffset now, CancellationToken ct)
        => ProviderScheduleService.IsAvailable(await db.ProviderSchedules.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProviderId == providerId, ct), now);
    // Caller starts a serializable transaction. All lifecycle writers lock this row
    // before reading job state or changing a cycle. Future Jobs writers must do likewise.
    public async Task<Provider?> LockAsync(Guid id, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            var rows = await db.Providers.FromSqlInterpolated(
                $"SELECT * FROM nearfix.providers WHERE provider_id = {id} FOR UPDATE").ToListAsync(ct);
            return rows.SingleOrDefault();
        }
        return await db.Providers.SingleOrDefaultAsync(x => x.ProviderId == id, ct);
    }

    public async Task<bool> EligibleAccountAsync(Guid userId, CancellationToken ct)
        => await db.Users.AnyAsync(x => x.UserId == userId && x.AccountStatus == "active", ct)
            && await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix", ct);

    public static void StartOfflineCycle(Provider provider, DateTime now)
    {
        provider.IsAvailable = false;
        provider.OfflineSinceUtc = now;
        provider.InactivityCycleId = Guid.NewGuid();
        provider.UpdatedAt = ServiceCategories.ServiceCatalog.Later(now, provider.UpdatedAt);
    }
}
