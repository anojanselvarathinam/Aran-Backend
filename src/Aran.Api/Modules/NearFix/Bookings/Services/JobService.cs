using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class JobProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public interface IJobService
{
    Task<JobPage> ListAsync(int page, int pageSize, string? status, CancellationToken ct);
    Task<JobResponse> ReadAsync(Guid id, CancellationToken ct);
    Task<JobResponse> StartAsync(Guid id, CancellationToken ct);
    Task<JobResponse> DecideStartAsync(Guid id, Guid requestId, bool approve, string? reason, CancellationToken ct);
    Task<StartWorkRequestResponse[]> StartRequestsAsync(Guid id, CancellationToken ct);
    Task<JobResponse> CompleteAsync(Guid id, CancellationToken ct);
    Task<JobResponse> ConfirmAsync(Guid id, CancellationToken ct);
    Task<JobHistoryResponse[]> HistoryAsync(Guid id, int page, int pageSize, CancellationToken ct);
}

public sealed class JobService(AranDbContext db, ProviderAvailabilityStore providers,
    JobLifecycle lifecycle, IHttpContextAccessor context, TimeProvider clock,
    IOptions<StartWorkOptions>? startOptions = null, NotificationService? notifications = null) : IJobService
{
    public async Task<JobPage> ListAsync(int page, int pageSize, string? status, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        if (status is not null && status is not (JobStatuses.Pending or JobStatuses.InProgress
            or JobStatuses.AwaitingConfirmation or JobStatuses.Disputed or JobStatuses.Completed or JobStatuses.Cancelled
            or JobStatuses.Terminated))
            throw new JobProblem(400, "Invalid job status filter.");
        var actor = await ActorAsync(ct);
        var query = Scope(actor);
        if (status is not null) query = query.Where(x => x.Status == status);
        var rows = await query.AsNoTracking().Include(x => x.Booking)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.JobId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        var ids = rows.Select(x => x.JobId).ToArray();
        var active = await db.StartWorkRequests.AsNoTracking()
            .Where(x => ids.Contains(x.JobId) && x.Status == StartWorkRequestStatuses.Pending)
            .ToDictionaryAsync(x => x.JobId, x => x.RequestId, ct);
        return new(rows.Select(x => ToResponse(x) with
            { ActiveStartRequestId = active.GetValueOrDefault(x.JobId) is var id && id != Guid.Empty ? id : null })
            .ToArray(), page, pageSize);
    }

    public async Task<JobResponse> ReadAsync(Guid id, CancellationToken ct)
    {
        var job = await OwnedAsync(id, await ActorAsync(ct), ct);
        var requestId = await db.StartWorkRequests.AsNoTracking()
            .Where(x => x.JobId == id && x.Status == StartWorkRequestStatuses.Pending)
            .Select(x => (Guid?)x.RequestId).SingleOrDefaultAsync(ct);
        return ToResponse(job) with { ActiveStartRequestId = requestId };
    }

    public async Task<JobResponse> StartAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await ActorAsync(ct);
        var job = await OwnedAsync(id, actor, ct);
        var provider = await providers.LockAsync(job.ProviderId, ct)
            ?? throw new JobProblem(409, "Provider is unavailable.");
        await db.Entry(job).ReloadAsync(ct);
        if (!actor.Provider || provider.UserId != actor.Id)
            throw new JobProblem(403, "Only the assigned provider may request Start Work.");
        if (job.Status != JobStatuses.Pending || job.Booking.Status != BookingStatuses.Accepted)
            throw new JobProblem(409, "Job is not eligible for Start Work.");
        if (!await db.Quotations.AnyAsync(x => x.JobId == id
            && x.Status == Aran.Api.Modules.NearFix.Quotations.QuotationStatuses.Approved, ct))
            throw new JobProblem(409, "Customer-approved quotation is required before Start Work.");
        if (!job.Booking.ArrivalVerified || !await db.ArrivalReports.AnyAsync(x => x.JobId == id
            && x.Status == ArrivalStatuses.Confirmed, ct))
            throw new JobProblem(409, "Customer-confirmed arrival is required before Start Work.");
        var now = clock.GetUtcNow().UtcDateTime;
        var active = await db.StartWorkRequests.SingleOrDefaultAsync(x => x.JobId == id
            && x.Status == StartWorkRequestStatuses.Pending, ct);
        if (active is not null && active.ExpiresAtUtc <= now)
        {
            ResolveRequest(active, StartWorkRequestStatuses.Expired, null, null, now);
            Notify(job.Booking.CustomerUserId, NotificationType.NearFixStartExpired, active.RequestId, ct);
            Notify(provider.UserId, NotificationType.NearFixStartExpired, active.RequestId, ct);
            await db.SaveChangesAsync(ct);
        }
        else if (active is not null)
            throw new JobProblem(409, "A Start Work request is already active.");
        var options = startOptions?.Value ?? new StartWorkOptions();
        if (options.ReminderAfterMinutes is <= 0 || options.ExpiryAfterMinutes is <= 0
            || options.ReminderAfterMinutes >= options.ExpiryAfterMinutes)
            throw new InvalidOperationException("Invalid NearFix Start Work timing configuration.");
        var request = new StartWorkRequest { RequestId = Guid.NewGuid(), JobId = id,
            CreatedAtUtc = now, UpdatedAtUtc = now,
            ReminderAtUtc = options.ReminderAfterMinutes is int reminder ? now.AddMinutes(reminder) : null,
            ExpiresAtUtc = options.ExpiryAfterMinutes is int expiry ? now.AddMinutes(expiry) : null };
        db.StartWorkRequests.Add(request);
        RecordRequest(request, null, actor.Id, null, now);
        Notify(job.Booking.CustomerUserId, NotificationType.NearFixStartRequested, request.RequestId, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToResponse(job) with { ActiveStartRequestId = request.RequestId };
    }

    public async Task<JobResponse> DecideStartAsync(Guid id, Guid requestId, bool approve, string? reason, CancellationToken ct)
    {
        if (requestId == Guid.Empty) throw new JobProblem(400, "Start Work request ID is required.");
        var cleanReason = reason?.Trim();
        if (!approve && cleanReason is not { Length: >= 3 and <= 1000 })
            throw new JobProblem(400, "A meaningful rejection reason is required.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await ActorAsync(ct);
        var job = await OwnedAsync(id, actor, ct);
        var provider = await providers.LockAsync(job.ProviderId, ct)
            ?? throw new JobProblem(409, "Provider is unavailable.");
        await db.Entry(job).ReloadAsync(ct);
        if (!actor.Customer || job.Booking.CustomerUserId != actor.Id)
            throw new JobProblem(403, "Only the booking customer may decide Start Work.");
        if (job.Status != JobStatuses.Pending || job.Booking.Status != BookingStatuses.Accepted)
            throw new JobProblem(409, "Job is not eligible for Start Work.");
        var request = await db.StartWorkRequests.SingleOrDefaultAsync(x => x.JobId == id && x.RequestId == requestId, ct)
            ?? throw new JobProblem(404, "Start Work request not found.");
        if (request.Status != StartWorkRequestStatuses.Pending)
            throw new JobProblem(409, "Start Work request is no longer active.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.ExpiresAtUtc <= now)
        {
            ResolveRequest(request, StartWorkRequestStatuses.Expired, null, null, now);
            Notify(job.Booking.CustomerUserId, NotificationType.NearFixStartExpired, request.RequestId, ct);
            Notify(provider.UserId, NotificationType.NearFixStartExpired, request.RequestId, ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            throw new JobProblem(409, "Start Work request expired.");
        }
        // Revalidate the start conditions at authorization time.
        if (approve && (!await db.Quotations.AnyAsync(x => x.JobId == id
                && x.Status == Aran.Api.Modules.NearFix.Quotations.QuotationStatuses.Approved, ct)
            || !job.Booking.ArrivalVerified || !await db.ArrivalReports.AnyAsync(x => x.JobId == id
                && x.Status == ArrivalStatuses.Confirmed, ct)))
            throw new JobProblem(409, "Approved quotation and confirmed arrival are required before work starts.");
        ResolveRequest(request, approve ? StartWorkRequestStatuses.Approved : StartWorkRequestStatuses.Rejected,
            actor.Id, approve ? null : cleanReason, now);
        if (approve) lifecycle.Transition(job, JobStatuses.Pending, JobStatuses.InProgress, actor.Id, now);
        Notify(provider.UserId,
            approve ? NotificationType.NearFixStartApproved : NotificationType.NearFixStartRejected,
            request.RequestId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(job);
    }

    public async Task<StartWorkRequestResponse[]> StartRequestsAsync(Guid id, CancellationToken ct)
    {
        _ = await OwnedAsync(id, await ActorAsync(ct), ct);
        return await db.StartWorkRequests.AsNoTracking().Where(x => x.JobId == id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Select(x => new StartWorkRequestResponse(x.RequestId, x.JobId, x.Status,
                x.CreatedAtUtc, x.UpdatedAtUtc, x.ReminderAtUtc, x.ExpiresAtUtc, x.Reason)).ToArrayAsync(ct);
    }

    private void ResolveRequest(StartWorkRequest request, string status, Guid? actor, string? reason, DateTime now)
    {
        request.Status = status; request.UpdatedAtUtc = now;
        request.ResolvedByUserId = actor; request.Reason = reason;
        RecordRequest(request, StartWorkRequestStatuses.Pending, actor, reason, now);
    }

    private void RecordRequest(StartWorkRequest request, string? previous, Guid? actor, string? reason, DateTime now)
        => db.StartWorkRequestHistory.Add(new StartWorkRequestHistory { HistoryId = Guid.NewGuid(),
            RequestId = request.RequestId, PreviousStatus = previous, NewStatus = request.Status,
            ActorUserId = actor, Reason = reason, CreatedAtUtc = now });

    public Task<JobResponse> CompleteAsync(Guid id, CancellationToken ct)
        => ChangeAsync(id, true, JobStatuses.InProgress, JobStatuses.AwaitingConfirmation, ct);

    public Task<JobResponse> ConfirmAsync(Guid id, CancellationToken ct)
        => ChangeAsync(id, false, JobStatuses.AwaitingConfirmation, JobStatuses.Completed, ct);

    public async Task<JobHistoryResponse[]> HistoryAsync(Guid id, int page, int pageSize, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        _ = await OwnedAsync(id, await ActorAsync(ct), ct);
        return await db.JobStatusHistory.AsNoTracking().Where(x => x.JobId == id)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.HistoryId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new JobHistoryResponse(x.HistoryId, x.JobId, x.PreviousStatus,
                x.NewStatus, x.ActorUserId, x.CreatedAtUtc)).ToArrayAsync(ct);
    }

    private async Task<JobResponse> ChangeAsync(Guid id, bool providerAction,
        string expected, string next, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await ActorAsync(ct);
        var job = await OwnedAsync(id, actor, ct);
        var provider = await providers.LockAsync(job.ProviderId, ct)
            ?? throw new JobProblem(409, "Provider is unavailable.");
        await db.Entry(job).ReloadAsync(ct);
        var allowed = providerAction ? actor.Provider && provider.UserId == actor.Id
            : actor.Customer && job.Booking.CustomerUserId == actor.Id;
        if (!allowed) throw new JobProblem(403, "This job action is not permitted for this participant.");
        var transitionId = lifecycle.Transition(job, expected, next, actor.Id, clock.GetUtcNow().UtcDateTime);
        if (next == JobStatuses.AwaitingConfirmation)
            Notify(job.Booking.CustomerUserId, NotificationType.NearFixWorkCompleted,
                job.JobId, ct, transitionId);
        if (next == JobStatuses.Completed)
            Notify(provider.UserId, NotificationType.NearFixCompletionConfirmed, job.JobId, ct);
        // Availability is derived from active jobs and existing provider restrictions.
        // Never flip IsAvailable/IsActive here: that would override an offline/admin restriction.
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToResponse(job);
    }

    private sealed record Actor(Guid Id, bool Customer, bool Provider);

    private async Task<Actor> ActorAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct))
            throw new JobProblem(403, "Job access denied.");
        var customer = await db.UserRoles.AnyAsync(x => x.UserId == id
            && x.Role.RoleCode == "normal_user" && x.Role.Scope == "shared", ct);
        var provider = await db.UserRoles.AnyAsync(x => x.UserId == id
            && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix", ct);
        if (!customer && !provider) throw new JobProblem(403, "Job access denied.");
        return new(id, customer, provider);
    }

    private IQueryable<Job> Scope(Actor actor) => db.Jobs.Where(x =>
        (actor.Customer && x.Booking.CustomerUserId == actor.Id)
        || (actor.Provider && x.Booking.Provider.UserId == actor.Id));

    private async Task<Job> OwnedAsync(Guid id, Actor actor, CancellationToken ct)
        => await Scope(actor).Include(x => x.Booking).SingleOrDefaultAsync(x => x.JobId == id, ct)
            ?? throw new JobProblem(404, "Job not found.");

    private static void ValidatePage(int page, int pageSize)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100)
            throw new JobProblem(400, "Invalid pagination.");
    }

    private static JobResponse ToResponse(Job job) => new(job.JobId, job.BookingId, job.ProviderId,
        job.Booking.CustomerUserId, job.Status, job.CreatedAtUtc, job.UpdatedAtUtc, job.StartedAtUtc,
        job.WorkCompletedAtUtc, job.ConfirmedAtUtc, job.CancelledAtUtc, null,
        job.TerminatedAtUtc, job.AdminVerifiedAtUtc, job.AdminVerifiedByUserId);

    private void Notify(Guid recipient, NotificationType type, Guid reference, CancellationToken ct,
        Guid? eventId = null)
        => notifications?.Stage(new NotificationWriteRequest(recipient, type, reference, eventId), ct);
}

public sealed class StartWorkOptions
{
    public int? ReminderAfterMinutes { get; set; } = 10;
    public int? ExpiryAfterMinutes { get; set; } = 15;
}
