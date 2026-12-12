using System.Data;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class JobEvidenceService(AranDbContext db, ProviderAvailabilityStore providers,
    JobLifecycle lifecycle, IHttpContextAccessor context, TimeProvider clock,
    NotificationService? notifications = null, AuditLogService? audit = null)
{
    private async Task<Guid> ActorAsync(string role, string scope, CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x => x.UserId == id
                && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == role
                && x.Role.Scope == scope, ct))
            throw new JobProblem(403, "Job access denied.");
        return id;
    }

    private async Task<Job> ParticipantAsync(Guid id, Guid actor, bool provider, CancellationToken ct)
        => await db.Jobs.Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == id && (provider
                ? x.Booking.Provider.UserId == actor : x.Booking.CustomerUserId == actor), ct)
            ?? throw new JobProblem(404, "Job not found.");

    public async Task<ArrivalResponse> ReportArrivalAsync(Guid id, ReportArrivalRequest input, CancellationToken ct)
    {
        if (input.Latitude is not double latitude || input.Longitude is not double longitude
            || !double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new JobProblem(400, "Valid GPS coordinates are required.");
        var actor = await ActorAsync("service_provider", "nearfix", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await ParticipantAsync(id, actor, true, ct);
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        if (job.Booking.Status != BookingStatuses.Accepted
            || job.Status is not (JobStatuses.Pending or JobStatuses.InProgress))
            throw new JobProblem(409, "Arrival cannot be reported for this job.");
        if (await db.ArrivalReports.AnyAsync(x => x.JobId == id, ct))
            throw new JobProblem(409, "Arrival was already reported.");
        var report = new ArrivalReport { ReportId = Guid.NewGuid(), JobId = id,
            Latitude = latitude, Longitude = longitude,
            ReportedAtUtc = clock.GetUtcNow().UtcDateTime };
        db.ArrivalReports.Add(report);
        // The customer must confirm the arrival before work can start.
        Notify(job.Booking.CustomerUserId, NotificationType.NearFixStartRequested, job.JobId, ct, report.ReportId);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(report);
    }

    public async Task<ArrivalResponse> ReadArrivalAsync(Guid id, CancellationToken ct)
    {
        // The booking customer and the assigned provider may both read the arrival state.
        Guid? customer = null, provider = null;
        try { customer = await ActorAsync("normal_user", "shared", ct); } catch (JobProblem) { }
        try { provider = await ActorAsync("service_provider", "nearfix", ct); } catch (JobProblem) { }
        if (customer is null && provider is null) throw new JobProblem(403, "Job access denied.");
        if (!await db.Jobs.AnyAsync(x => x.JobId == id
                && ((customer != null && x.Booking.CustomerUserId == customer)
                    || (provider != null && x.Booking.Provider.UserId == provider)), ct))
            throw new JobProblem(404, "Job not found.");
        var report = await db.ArrivalReports.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id, ct)
            ?? throw new JobProblem(404, "Arrival report not found.");
        return ToResponse(report);
    }

    public async Task<ArrivalResponse> DecideArrivalAsync(Guid id, ArrivalDecisionRequest input,
        bool confirm, CancellationToken ct)
    {
        if (input.ReportId == Guid.Empty) throw new JobProblem(400, "Arrival report ID is required.");
        var reason = input.Reason?.Trim();
        if (!confirm && reason is not { Length: >= 3 and <= 1000 })
            throw new JobProblem(400, "A meaningful arrival dispute reason is required.");
        var actor = await ActorAsync("normal_user", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await ParticipantAsync(id, actor, false, ct);
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        if (job.Booking.Status != BookingStatuses.Accepted || job.Status == JobStatuses.Cancelled)
            throw new JobProblem(409, "Arrival can no longer be decided.");
        var report = await db.ArrivalReports.SingleOrDefaultAsync(x => x.JobId == id
            && x.ReportId == input.ReportId, ct) ?? throw new JobProblem(404, "Arrival report not found.");
        if (report.Status != ArrivalStatuses.Pending)
            throw new JobProblem(409, "Arrival report was already decided.");
        report.Status = confirm ? ArrivalStatuses.Confirmed : ArrivalStatuses.Disputed;
        report.DecidedByUserId = actor;
        report.DecidedAtUtc = clock.GetUtcNow().UtcDateTime;
        report.DisputeReason = confirm ? null : reason;
        job.Booking.ArrivalVerified = confirm;
        // Arrival confirmation only records the arrival. Work starts only through the provider's
        // Start Work request and the customer's explicit authorization (JobService).
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(report);
    }

    public async Task<CompletionReviewResponse> RejectCompletionAsync(Guid id, string? reason, CancellationToken ct)
    {
        var clean = reason?.Trim();
        if (clean is not { Length: >= 3 and <= 1000 })
            throw new JobProblem(400, "A meaningful completion rejection reason is required.");
        var actor = await ActorAsync("normal_user", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await ParticipantAsync(id, actor, false, ct);
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        lifecycle.Transition(job, JobStatuses.AwaitingConfirmation, JobStatuses.Disputed, actor, now);
        var review = new CompletionReview { ReviewId = Guid.NewGuid(), JobId = id,
            Source = CompletionReviewSources.CustomerRejection, CustomerReason = clean,
            CreatedAtUtc = now };
        db.CompletionReviews.Add(review);
        Notify(job.Booking.Provider.UserId, NotificationType.NearFixCompletionRejected,
            job.JobId, ct, review.ReviewId);
        await NotifyAdminsAsync(NotificationType.NearFixCompletionRejected, job.JobId, review.ReviewId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(review, job.Status);
    }

    public async Task<CompletionReviewQueueItem[]> ReviewQueueAsync(CancellationToken ct)
    {
        return (await ReviewQueuePageAsync(1, 100, null, null, null, ct)).Items;
    }

    public async Task<AdminPage<CompletionReviewQueueItem>> ReviewQueuePageAsync(int page, int pageSize,
        string? status, Guid? providerId, Guid? customerId, CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue
            || status is not null && status is not (JobStatuses.AwaitingConfirmation or JobStatuses.Disputed))
            throw new JobProblem(400, "Invalid review queue filter.");
        var query = db.Jobs.AsNoTracking()
            .Where(x => x.Status == JobStatuses.AwaitingConfirmation || x.Status == JobStatuses.Disputed);
        if (status is not null) query = query.Where(x => x.Status == status);
        if (providerId is not null) query = query.Where(x => x.ProviderId == providerId);
        if (customerId is not null) query = query.Where(x => x.Booking.CustomerUserId == customerId);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(x => x.WorkCompletedAtUtc).ThenBy(x => x.JobId)
            .Select(x => new CompletionReviewQueueItem(x.JobId, x.BookingId, x.Status,
                x.WorkCompletedAtUtc,
                db.CompletionReviews.Where(r => r.JobId == x.JobId)
                    .OrderByDescending(r => r.CreatedAtUtc).Select(r => (Guid?)r.ReviewId).FirstOrDefault(),
                db.CompletionReviews.Where(r => r.JobId == x.JobId)
                    .OrderByDescending(r => r.CreatedAtUtc).Select(r => r.Status).FirstOrDefault()))
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(items, page, pageSize, total);
    }

    public async Task<CompletionReviewResponse> OpenNoConfirmationReviewAsync(Guid id, CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await db.Jobs.SingleOrDefaultAsync(x => x.JobId == id, ct)
            ?? throw new JobProblem(404, "Job not found.");
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        if (job.Status != JobStatuses.AwaitingConfirmation)
            throw new JobProblem(409, "Job is not awaiting customer confirmation.");
        if (job.WorkCompletedAtUtc is not DateTime completedAt
            || clock.GetUtcNow().UtcDateTime < completedAt.Add(JobTimers.CompletionResponse))
            throw new JobProblem(409, "The customer response window is still open.");
        var existing = await db.CompletionReviews.Where(x => x.JobId == id
            && x.Source == CompletionReviewSources.NoConfirmation && x.CreatedAtUtc >= completedAt)
            .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (existing is not null) return ToResponse(existing, job.Status);
        var review = new CompletionReview { ReviewId = Guid.NewGuid(), JobId = id,
            Source = CompletionReviewSources.NoConfirmation,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
        db.CompletionReviews.Add(review);
        await NotifyAdminsAsync(NotificationType.NearFixCompletionReviewDue, job.JobId, review.ReviewId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(review, job.Status);
    }

    public async Task<CompletionReviewResponse> ReadReviewAsync(Guid id, CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        var review = await db.CompletionReviews.AsNoTracking().Include(x => x.Job)
            .Where(x => x.JobId == id).OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Completion review not found.");
        return ToResponse(review, review.Job.Status);
    }

    public async Task<CompletionReviewResponse> MarkReviewedAsync(Guid id, string? note, CancellationToken ct)
    {
        var clean = note?.Trim();
        if (clean is not { Length: >= 3 and <= 2000 })
            throw new JobProblem(400, "An Admin review note is required.");
        var actor = await ActorAsync("admin", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var review = await db.CompletionReviews.Include(x => x.Job)
            .Where(x => x.JobId == id).OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Completion review not found.");
        _ = await providers.LockAsync(review.Job.ProviderId, ct);
        await db.Entry(review).ReloadAsync(ct);
        if (review.Status != CompletionReviewStatuses.Open)
            throw new JobProblem(409, "Completion review is already marked reviewed.");
        review.Status = CompletionReviewStatuses.Reviewed;
        review.ReviewedByUserId = actor;
        review.ReviewedAtUtc = clock.GetUtcNow().UtcDateTime;
        review.AdminNote = clean;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(review, review.Job.Status);
    }

    public async Task<JobIssueResponse> ReportIssueAsync(Guid id, JobIssueRequest input, CancellationToken ct)
    {
        if (input.Category is not (JobIssueCategories.ProviderLeft or JobIssueCategories.WorkIncomplete
            or JobIssueCategories.ProviderNotResponding or JobIssueCategories.Other)
            || input.Description?.Trim() is not { Length: >= 3 and <= 2000 } description)
            throw new JobProblem(400, "A valid issue category and description are required.");
        var actor = await ActorAsync("normal_user", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await ParticipantAsync(id, actor, false, ct);
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        if (job.Booking.Status != BookingStatuses.Accepted || job.Status != JobStatuses.InProgress)
            throw new JobProblem(409, "Issue reporting requires work in progress.");
        var now = clock.GetUtcNow().UtcDateTime;
        var issue = new JobIssue { IssueId = Guid.NewGuid(), JobId = id,
            Category = input.Category, Description = description, ReportedByUserId = actor,
            ReportedAtUtc = now };
        lifecycle.Transition(job, JobStatuses.InProgress, JobStatuses.Disputed, actor, now);
        db.JobIssues.Add(issue);
        Notify(job.Booking.Provider.UserId, NotificationType.NearFixIssueReported,
            job.JobId, ct, issue.IssueId);
        await NotifyAdminsAsync(NotificationType.NearFixIssueReported, job.JobId, issue.IssueId, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(issue, job.Status);
    }

    public async Task<AdminJobCaseResponse> ReadCaseAsync(Guid id, CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        var job = await db.Jobs.AsNoTracking().Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == id, ct)
            ?? throw new JobProblem(404, "Job not found.");
        var arrival = await db.ArrivalReports.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id, ct);
        var reviews = await db.CompletionReviews.AsNoTracking().Where(x => x.JobId == id)
            .OrderBy(x => x.CreatedAtUtc).ToArrayAsync(ct);
        var issues = await db.JobIssues.AsNoTracking().Where(x => x.JobId == id)
            .OrderBy(x => x.ReportedAtUtc).ToArrayAsync(ct);
        var resolutions = await db.JobResolutions.AsNoTracking().Where(x => x.JobId == id)
            .OrderBy(x => x.CreatedAtUtc).ToArrayAsync(ct);
        return new(id, job.BookingId, job.Booking.CustomerUserId, job.Booking.Provider.UserId,
            job.Status, job.Booking.Status, job.WorkCompletedAtUtc,
            job.Status == JobStatuses.AwaitingConfirmation ? job.WorkCompletedAtUtc?.Add(JobTimers.CompletionResponse) : null,
            arrival is null ? null : new AdminArrivalEvidence(arrival.ReportId, arrival.Latitude,
                arrival.Longitude, arrival.ReportedAtUtc, arrival.Status, arrival.DecidedAtUtc,
                arrival.DisputeReason), reviews.Select(x => ToResponse(x, job.Status)).ToArray(),
            issues.Select(x => ToResponse(x, job.Status)).ToArray(),
            resolutions.Select(x => ToResponse(x, job.Status, job.Booking.Status)).ToArray());
    }

    public async Task<JobResolutionResponse> ResolveAsync(Guid id, JobResolutionRequest input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim();
        var evidence = input.EvidenceSummary?.Trim();
        if (reason is not { Length: >= 3 and <= 2000 }
            || input.Outcome is not (JobResolutionOutcomes.ResumeWork or JobResolutionOutcomes.VerifiedCompletion
                or JobResolutionOutcomes.TerminateIncomplete or JobResolutionOutcomes.ContinueInvestigation)
            || input.Outcome == JobResolutionOutcomes.VerifiedCompletion
                && evidence is not { Length: >= 3 and <= 2000 })
            throw new JobProblem(400, "A valid outcome, reason, and required evidence summary are required.");
        if (evidence is { Length: > 2000 }) throw new JobProblem(400, "Evidence summary is too long.");
        var actor = await ActorAsync("admin", "shared", ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await db.Jobs.Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == id, ct)
            ?? throw new JobProblem(404, "Job not found.");
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        await db.Entry(job.Booking).ReloadAsync(ct);
        if (job.Booking.Status != BookingStatuses.Accepted
            || job.Status is not (JobStatuses.Disputed or JobStatuses.AwaitingConfirmation))
            throw new JobProblem(409, "Job is not eligible for Admin resolution.");
        var now = clock.GetUtcNow().UtcDateTime;
        var disputed = job.Status == JobStatuses.Disputed;
        if (input.Outcome == JobResolutionOutcomes.ResumeWork && !disputed)
            throw new JobProblem(409, "This outcome requires a disputed job.");
        if (disputed && !await db.JobIssues.AnyAsync(x => x.JobId == id, ct)
            && !await db.CompletionReviews.AnyAsync(x => x.JobId == id
                && x.Source == CompletionReviewSources.CustomerRejection, ct))
            throw new JobProblem(409, "No eligible dispute evidence exists.");
        if (job.Status == JobStatuses.AwaitingConfirmation
            && (job.WorkCompletedAtUtc is not DateTime completedAt
                || now < completedAt.Add(JobTimers.CompletionResponse)
                || !await db.CompletionReviews.AnyAsync(x => x.JobId == id
                    && x.Source == CompletionReviewSources.NoConfirmation
                    && x.CreatedAtUtc >= completedAt, ct)))
            throw new JobProblem(409, "Completion response review is not eligible yet.");
        if (input.Outcome == JobResolutionOutcomes.ContinueInvestigation)
        {
            var existing = await db.JobResolutions.Where(x => x.JobId == id
                    && x.Outcome == JobResolutionOutcomes.ContinueInvestigation
                    && x.Reason == reason && x.EvidenceSummary == evidence)
                .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (existing is not null) return ToResponse(existing, job.Status, job.Booking.Status);
        }
        var resolution = new JobResolution { ResolutionId = Guid.NewGuid(), JobId = id,
            Outcome = input.Outcome!, Reason = reason, EvidenceSummary = evidence,
            AdminUserId = actor, CreatedAtUtc = now };
        switch (input.Outcome)
        {
            case JobResolutionOutcomes.ResumeWork:
                lifecycle.Transition(job, JobStatuses.Disputed, JobStatuses.InProgress, actor, now);
                NotifyBoth(job, NotificationType.NearFixWorkResumed, resolution.ResolutionId, ct);
                break;
            case JobResolutionOutcomes.VerifiedCompletion:
                lifecycle.Transition(job, job.Status, JobStatuses.Completed, actor, now, adminVerified: true);
                NotifyBoth(job, NotificationType.NearFixAdminVerifiedCompletion, resolution.ResolutionId, ct);
                break;
            case JobResolutionOutcomes.TerminateIncomplete:
                lifecycle.Transition(job, job.Status, JobStatuses.Terminated, actor, now);
                job.Booking.Status = BookingStatuses.Terminated;
                job.Booking.TerminatedAtUtc = now;
                job.Booking.UpdatedAtUtc = now;
                job.Booking.Reason = reason.Length <= 1000 ? reason : reason[..1000];
                job.Booking.TransportChargeEligible = false;
                db.BookingStatusHistory.Add(new BookingStatusHistory { HistoryId = Guid.NewGuid(),
                    BookingId = job.BookingId, PreviousStatus = BookingStatuses.Accepted,
                    NewStatus = BookingStatuses.Terminated, ActorUserId = actor,
                    Reason = job.Booking.Reason, CreatedAtUtc = now });
                NotifyBoth(job, NotificationType.NearFixJobTerminated, resolution.ResolutionId, ct);
                break;
        }
        db.JobResolutions.Add(resolution);
        audit?.Stage(new AuditLogWriteRequest(actor, AuditModule.NearFix,
            AuditAction.StatusChanged, AuditEntityType.JobResolution, resolution.ResolutionId), ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return ToResponse(resolution, job.Status, job.Booking.Status);
    }

    private void Notify(Guid recipient, NotificationType type, Guid reference, CancellationToken ct,
        Guid? eventId = null)
        => notifications?.Stage(new NotificationWriteRequest(recipient, type, reference, eventId), ct);
    private void NotifyBoth(Job job, NotificationType type, Guid eventId, CancellationToken ct)
    {
        Notify(job.Booking.CustomerUserId, type, job.JobId, ct, eventId);
        Notify(job.Booking.Provider.UserId, type, job.JobId, ct, eventId);
    }
    private async Task NotifyAdminsAsync(NotificationType type, Guid jobId, Guid eventId, CancellationToken ct)
    {
        if (notifications is null) return;
        var admins = await db.UserRoles.AsNoTracking().Where(x => x.Role.RoleCode == "admin"
            && x.Role.Scope == "shared" && x.User.AccountStatus == "active")
            .Select(x => x.UserId).Distinct().ToArrayAsync(ct);
        foreach (var admin in admins) Notify(admin, type, jobId, ct, eventId);
    }
    private static JobIssueResponse ToResponse(JobIssue x, string status)
        => new(x.IssueId, x.JobId, x.Category, x.Description, x.ReportedByUserId,
            x.ReportedAtUtc, status);
    private static JobResolutionResponse ToResponse(JobResolution x, string status, string bookingStatus)
        => new(x.ResolutionId, x.JobId, x.Outcome, x.Reason, x.EvidenceSummary,
            x.AdminUserId, x.CreatedAtUtc, status, bookingStatus);

    private static ArrivalResponse ToResponse(ArrivalReport x) => new(x.ReportId, x.JobId,
        x.Status, x.ReportedAtUtc, x.DecidedAtUtc, x.DisputeReason);
    private static CompletionReviewResponse ToResponse(CompletionReview x, string jobStatus)
        => new(x.ReviewId, x.JobId, jobStatus, x.Source, x.Status, x.CustomerReason,
            x.CreatedAtUtc, x.ReviewedByUserId, x.ReviewedAtUtc, x.AdminNote);
}
