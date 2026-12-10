using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

// Shares the caller's scoped context and transaction. No nested transaction or commit:
// booking acceptance, job creation and both histories succeed or roll back together.
public sealed class JobLifecycle(AranDbContext db)
{
    public async Task CreateAsync(Booking booking, Guid actor, DateTime now, CancellationToken ct)
    {
        RequireTransaction();
        if (booking.Status != BookingStatuses.Accepted
            || await db.Jobs.AnyAsync(x => x.BookingId == booking.BookingId, ct))
            throw new BookingProblem(409, "Booking already has a job or is not accepted.");
        var job = new Job { JobId = Guid.NewGuid(), BookingId = booking.BookingId,
            ProviderId = booking.ProviderId, CreatedAtUtc = now, UpdatedAtUtc = now };
        db.Jobs.Add(job);
        if (booking.LabourPriceVersionId is Guid priceVersionId
            && booking.AgreedLabourChargeLkr is decimal labourCharge)
        {
            var price = await db.ServiceLabourChargeVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.VersionId == priceVersionId
                    && x.ServiceId == booking.ServiceId && x.AmountLkr == labourCharge, ct);
            if (price is null) throw new BookingProblem(409, "The booking labour price snapshot is invalid.");
            db.JobFinancialAmounts.Add(new JobFinancialAmount { JobId = job.JobId,
                LabourLkr = labourCharge, ApprovedByUserId = price.ChangedByAdminUserId,
                ApprovedAtUtc = price.EffectiveAtUtc, LabourPriceVersionId = price.VersionId });
        }
        Record(job, null, actor, now);
    }

    /// <summary>
    /// Starts a pending job on the customer's on-site consent ("Confirm &amp; Start Job" in the app).
    /// The database only accepts InProgress with an Approved Start Work request and its history,
    /// so the same records the provider-request/customer-approve path writes are written here.
    /// Shares the caller's transaction; the caller saves and commits.
    /// </summary>
    public async Task StartWithCustomerConsentAsync(Job job, Guid customer, DateTime now, CancellationToken ct)
    {
        RequireTransaction();
        if (job.Status != JobStatuses.Pending) return;
        var request = await db.StartWorkRequests.SingleOrDefaultAsync(x => x.JobId == job.JobId
            && x.Status == StartWorkRequestStatuses.Pending, ct);
        if (request is null)
        {
            request = new StartWorkRequest { RequestId = Guid.NewGuid(), JobId = job.JobId,
                CreatedAtUtc = now, UpdatedAtUtc = now };
            db.StartWorkRequests.Add(request);
            db.StartWorkRequestHistory.Add(new StartWorkRequestHistory { HistoryId = Guid.NewGuid(),
                RequestId = request.RequestId, PreviousStatus = null, NewStatus = request.Status,
                ActorUserId = customer, CreatedAtUtc = now });
            await db.SaveChangesAsync(ct);
        }
        var approvedAt = now.AddMilliseconds(1) <= request.UpdatedAtUtc ? request.UpdatedAtUtc.AddMilliseconds(1) : now.AddMilliseconds(1);
        request.Status = StartWorkRequestStatuses.Approved;
        request.UpdatedAtUtc = approvedAt;
        request.ResolvedByUserId = customer;
        db.StartWorkRequestHistory.Add(new StartWorkRequestHistory { HistoryId = Guid.NewGuid(),
            RequestId = request.RequestId, PreviousStatus = StartWorkRequestStatuses.Pending,
            NewStatus = StartWorkRequestStatuses.Approved, ActorUserId = customer, CreatedAtUtc = approvedAt });
        Transition(job, JobStatuses.Pending, JobStatuses.InProgress, customer, approvedAt);
    }

    public Guid Transition(Job job, string expected, string next, Guid actor, DateTime now,
        bool adminVerified = false)
    {
        RequireTransaction();
        if (job.Status != expected) throw new JobProblem(409, "Job is not in the required state.");
        if ((expected, next) is not ((JobStatuses.Pending, JobStatuses.InProgress)
            or (JobStatuses.InProgress, JobStatuses.AwaitingConfirmation)
            or (JobStatuses.AwaitingConfirmation, JobStatuses.Completed)
            or (JobStatuses.AwaitingConfirmation, JobStatuses.Disputed)
            or (JobStatuses.InProgress, JobStatuses.Disputed)
            or (JobStatuses.Disputed, JobStatuses.InProgress)
            or (JobStatuses.Disputed, JobStatuses.Completed)
            or (JobStatuses.AwaitingConfirmation, JobStatuses.Terminated)
            or (JobStatuses.Disputed, JobStatuses.Terminated)
            or (JobStatuses.Pending, JobStatuses.Cancelled)))
            throw new JobProblem(409, "Invalid job transition.");
        // Monotonic timestamps also protect against a clock adjustment between requests.
        now = now <= job.UpdatedAtUtc ? job.UpdatedAtUtc.AddTicks(10) : now;
        job.Status = next;
        job.UpdatedAtUtc = now;
        if (next == JobStatuses.InProgress)
        {
            job.StartedAtUtc ??= now;
            job.WorkCompletedAtUtc = null;
        }
        if (next == JobStatuses.AwaitingConfirmation) job.WorkCompletedAtUtc = now;
        if (next == JobStatuses.Completed && !adminVerified)
            job.ConfirmedAtUtc = now;
        if (next == JobStatuses.Completed && adminVerified)
        {
            job.AdminVerifiedAtUtc = now;
            job.AdminVerifiedByUserId = actor;
        }
        if (next == JobStatuses.Cancelled) job.CancelledAtUtc = now;
        if (next == JobStatuses.Terminated)
        {
            job.TerminatedAtUtc = now;
            job.TerminatedByUserId = actor;
        }
        return Record(job, expected, actor, now);
    }

    private Guid Record(Job job, string? previous, Guid actor, DateTime now)
    {
        var id = Guid.NewGuid();
        db.JobStatusHistory.Add(new JobStatusHistory { HistoryId = id, JobId = job.JobId,
            PreviousStatus = previous, NewStatus = job.Status, ActorUserId = actor, CreatedAtUtc = now });
        return id;
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Job changes require the booking/provider transaction.");
    }
}
