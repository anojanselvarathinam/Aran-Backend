using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

// Reads the durable job that acceptance reserves. Callers performing mutations
// first lock nearfix.providers and use the same scoped DbContext and transaction.
public sealed class BookingJobState(AranDbContext db) : IProviderJobState
{
    public async Task<ProviderJobState> ReadAsync(Guid providerId, CancellationToken ct = default)
    {
        try
        {
            // Legacy accepted bookings must be backfilled by the Jobs migration.
            // An orphan reservation is inconsistent, not evidence of availability.
            if (await db.Bookings.AnyAsync(x => x.ProviderId == providerId
                && x.Status == BookingStatuses.Accepted && !db.Jobs.Any(j => j.BookingId == x.BookingId), ct))
                return ProviderJobState.Unavailable;
            var ids = await db.Jobs.AsNoTracking()
                .Where(x => x.ProviderId == providerId && (x.Status == JobStatuses.Pending
                    || x.Status == JobStatuses.InProgress || x.Status == JobStatuses.AwaitingConfirmation
                    || x.Status == JobStatuses.Disputed))
                .Select(x => x.JobId).Take(2).ToArrayAsync(ct);
            return ids.Length > 1 ? ProviderJobState.Unavailable
                : new ProviderJobState(true, ids.Length == 1 ? ids[0] : null);
        }
        catch (DbException)
        {
            // A missing migration, failed connection or denied table access must
            // never be interpreted as confirmed absence of active work.
            return ProviderJobState.Unavailable;
        }
    }
}
