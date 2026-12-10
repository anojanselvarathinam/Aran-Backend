using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Security;

internal static class AuthenticationLock
{
    // All recovery and mobile-session mutations lock the account first, across instances.
    // SQLite tests serialize writes through their transaction; PostgreSQL uses this row lock.
    internal static async Task UserAsync(AranDbContext db, Guid id, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT user_id FROM public.users WHERE user_id = {id} FOR UPDATE", ct);
    }
}
