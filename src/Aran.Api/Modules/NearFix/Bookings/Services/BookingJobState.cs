using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

// Reads the same durable row that acceptance reserves. Callers performing mutations
// first lock nearfix.providers and use the same scoped DbContext and transaction.
public sealed class BookingJobState(AranDbContext db) : IProviderJobState
{
    public async Task<ProviderJobState> ReadAsync(Guid providerId, CancellationToken ct = default)
    {
        try
        {
            var ids = await db.Bookings.AsNoTracking()
                .Where(x => x.ProviderId == providerId && x.Status == BookingStatuses.Accepted)
                .Select(x => x.BookingId).Take(2).ToArrayAsync(ct);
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
