using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class ProviderNavigationService(AranDbContext db, IHttpContextAccessor context,
    IRoutingService routing)
{
    public async Task<RoutingResult> ReadAsync(Guid jobId, CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var userId))
            throw new JobProblem(403, "Navigation access denied.");
        var job = await db.Jobs.AsNoTracking().Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == jobId, ct);
        if (job is null || job.Booking.Provider.UserId != userId
            || !await db.Users.AnyAsync(x => x.UserId == userId && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.RoleCode == "service_provider"
                && x.Role.Scope == "nearfix", ct))
            throw new JobProblem(404, "Job not found.");
        if (job.Booking.Status != BookingStatuses.Accepted
            || job.Status is not (JobStatuses.Pending or JobStatuses.InProgress or JobStatuses.AwaitingConfirmation or JobStatuses.Disputed))
            throw new JobProblem(409, "Navigation is unavailable for this job state.");
        var provider = job.Booking.Provider;
        if (provider.Latitude is not double lat || provider.Longitude is not double lon
            || !double.IsFinite(lat) || lat is < -90 or > 90 || !double.IsFinite(lon) || lon is < -180 or > 180)
            return new(false, "OpenRouteService", "unavailable", "provider_location_unavailable", null, null,
                null, null, null, null, Array.Empty<NavigationInstruction>(), DateTime.UtcNow);
        return await routing.GetRouteAsync(new(lat, lon), new(job.Booking.CustomerLatitude,
            job.Booking.CustomerLongitude), userId.ToString("N"), ct);
    }
}
