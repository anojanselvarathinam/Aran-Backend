using System.Data;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed record RatingSubmitRequest(int Stars, string? ReviewText);
public sealed record RatingReasonRequest(string Reason);
public sealed record RatingModerationRequest(bool Hide, string Reason);
public sealed record RatingView(Guid RatingId, Guid JobId, string Direction, int Stars,
    string? ReviewText, DateTime SubmittedAtUtc, DateTime? PublishedAtUtc,
    string ModerationStatus, bool IsOwnRating);
public sealed record RatingSummary(decimal? AverageRating, int PublishedCount,
    int OneStar, int TwoStars, int ThreeStars, int FourStars, int FiveStars);
public sealed record RatingPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);
public sealed record RatingAdminDetail(JobRating Rating, JobRatingModeration[] History);

public sealed class JobRatingService(AranDbContext db, IHttpContextAccessor context,
    TimeProvider clock, NotificationService notifications)
{
    private async Task<(Guid Id, bool Customer, bool Provider, bool Admin)> ActorAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct))
            throw new JobProblem(403, "Rating access denied.");
        var roles = await db.UserRoles.AsNoTracking().Where(x => x.UserId == id)
            .Select(x => new { x.Role.RoleCode, x.Role.Scope }).ToArrayAsync(ct);
        return (id, roles.Any(x => x.RoleCode == "normal_user" && x.Scope == "shared"),
            roles.Any(x => x.RoleCode == "service_provider" && x.Scope == "nearfix"),
            roles.Any(x => x.RoleCode == "admin" && x.Scope == "shared"));
    }

    private async Task<(Job Job, Guid ProviderUserId, bool IsCustomer)> ParticipantJobAsync(
        Guid jobId, CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var job = await db.Jobs.Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == jobId, ct)
            ?? throw new JobProblem(404, "Job not found.");
        var customer = actor.Customer && job.Booking.CustomerUserId == actor.Id;
        var provider = actor.Provider && job.Booking.Provider.UserId == actor.Id;
        if (!customer && !provider) throw new JobProblem(404, "Job not found.");
        return (job, job.Booking.Provider.UserId, customer);
    }

    private static DateTime CompletedAt(Job job)
        => job.ConfirmedAtUtc ?? job.AdminVerifiedAtUtc ?? job.UpdatedAtUtc;

    public async Task<RatingView> SubmitAsync(Guid jobId, RatingSubmitRequest request, CancellationToken ct)
    {
        if (request.Stars is < 1 or > 5) throw new JobProblem(400, "Stars must be between 1 and 5.");
        var reviewText = request.ReviewText?.Trim();
        if (reviewText is { Length: > 2000 }) throw new JobProblem(400, "Review text is too long.");
        if (reviewText?.Length == 0) reviewText = null;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var (job, providerUserId, isCustomer) = await ParticipantJobAsync(jobId, ct);
        if (job.Status != JobStatuses.Completed) throw new JobProblem(409, "Only completed jobs can be rated.");
        var reviewer = isCustomer ? job.Booking.CustomerUserId : providerUserId;
        var reviewed = isCustomer ? providerUserId : job.Booking.CustomerUserId;
        if (reviewer == reviewed) throw new JobProblem(409, "Self-rating is not allowed.");
        var direction = isCustomer ? RatingDirections.CustomerToProvider : RatingDirections.ProviderToCustomer;
        if (await db.JobRatings.AnyAsync(x => x.JobId == jobId && x.Direction == direction, ct))
            throw new JobProblem(409, "A rating was already submitted for this job and direction.");
        var now = clock.GetUtcNow().UtcDateTime;
        var other = await db.JobRatings.SingleOrDefaultAsync(x => x.JobId == jobId, ct);
        // A customer's rating of the provider is published at once; the provider's rating of the
        // customer stays private until the customer rates too or 48 hours pass.
        var publish = isCustomer || other is not null || now >= CompletedAt(job).AddHours(48);
        var rating = new JobRating { RatingId = Guid.NewGuid(), JobId = jobId,
            ReviewerUserId = reviewer, ReviewedUserId = reviewed, ProviderId = job.ProviderId,
            Direction = direction, Stars = request.Stars, ReviewText = reviewText,
            SubmittedAtUtc = now, PublishedAtUtc = publish ? now : null };
        db.JobRatings.Add(rating);
        if (other is not null && other.PublishedAtUtc is null)
        {
            other.PublishedAtUtc = now;
            NotifyPublished(other, ct);
        }
        if (publish) NotifyPublished(rating, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToView(rating, true);
    }

    private void NotifyPublished(JobRating rating, CancellationToken ct)
    {
        if (rating.ModerationStatus != RatingModerationStatuses.Hidden)
            notifications.Stage(new(rating.ReviewedUserId, NotificationType.NearFixRatingPublished,
                rating.RatingId), ct);
    }

    private static RatingView ToView(JobRating rating, bool own) => new(rating.RatingId,
        rating.JobId, rating.Direction, rating.Stars, rating.ReviewText,
        rating.SubmittedAtUtc, rating.PublishedAtUtc, rating.ModerationStatus, own);

    public async Task<RatingView[]> JobReviewsAsync(Guid jobId, CancellationToken ct)
    {
        var (job, providerUserId, isCustomer) = await ParticipantJobAsync(jobId, ct);
        var actorId = isCustomer ? job.Booking.CustomerUserId : providerUserId;
        var rows = await db.JobRatings.AsNoTracking().Where(x => x.JobId == jobId
            && (x.ReviewerUserId == actorId || x.PublishedAtUtc != null
                && x.ModerationStatus != RatingModerationStatuses.Hidden))
            .OrderBy(x => x.SubmittedAtUtc).ToArrayAsync(ct);
        return rows.Select(x => ToView(x, x.ReviewerUserId == actorId)).ToArray();
    }

    public async Task<RatingPage<RatingView>> ProviderReviewsAsync(Guid providerId,
        int page, int pageSize, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        if (!await db.Providers.AnyAsync(x => x.ProviderId == providerId && x.IsActive, ct))
            throw new JobProblem(404, "Provider not found.");
        var query = PublicRatings().Where(x => x.ProviderId == providerId
            && x.Direction == RatingDirections.CustomerToProvider);
        var count = await query.LongCountAsync(ct);
        var rows = await query.OrderByDescending(x => x.PublishedAtUtc).ThenByDescending(x => x.RatingId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(rows.Select(x => ToView(x, false)).ToArray(), page, pageSize, count);
    }

    public Task<RatingSummary> ProviderSummaryAsync(Guid providerId, CancellationToken ct)
        => SummaryAsync(PublicRatings().Where(x => x.ProviderId == providerId
            && x.Direction == RatingDirections.CustomerToProvider), ct);

    public async Task<RatingSummary> CustomerSummaryAsync(Guid jobId, CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var job = await db.Jobs.Include(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.JobId == jobId && x.Booking.Provider.UserId == actor.Id, ct);
        if (!actor.Provider || job is null) throw new JobProblem(404, "Job not found.");
        return await SummaryAsync(PublicRatings().Where(x => x.ReviewedUserId == job.Booking.CustomerUserId
            && x.Direction == RatingDirections.ProviderToCustomer), ct);
    }

    private IQueryable<JobRating> PublicRatings() => db.JobRatings.AsNoTracking()
        .Where(x => x.PublishedAtUtc != null && x.ModerationStatus != RatingModerationStatuses.Hidden
            && x.Job.Status == JobStatuses.Completed);

    private static async Task<RatingSummary> SummaryAsync(IQueryable<JobRating> query, CancellationToken ct)
    {
        var stars = await query.Select(x => x.Stars).ToArrayAsync(ct);
        return new(stars.Length == 0 ? null : decimal.Round((decimal)stars.Sum() / stars.Length, 2),
            stars.Length, stars.Count(x => x == 1), stars.Count(x => x == 2),
            stars.Count(x => x == 3), stars.Count(x => x == 4), stars.Count(x => x == 5));
    }

    public async Task ReportAsync(Guid jobId, Guid ratingId, RatingReasonRequest request, CancellationToken ct)
    {
        var reason = CleanReason(request.Reason);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var (job, providerUserId, isCustomer) = await ParticipantJobAsync(jobId, ct);
        var actor = isCustomer ? job.Booking.CustomerUserId : providerUserId;
        var rating = await db.JobRatings.SingleOrDefaultAsync(x => x.RatingId == ratingId && x.JobId == jobId, ct)
            ?? throw new JobProblem(404, "Rating not found.");
        if (rating.ReviewedUserId != actor || rating.PublishedAtUtc is null
            || rating.ModerationStatus != RatingModerationStatuses.Clear)
            throw new JobProblem(409, "Rating cannot be reported.");
        rating.ModerationStatus = RatingModerationStatuses.Reported;
        rating.ReportedAtUtc = clock.GetUtcNow().UtcDateTime;
        rating.ReportedByUserId = actor;
        rating.ReportReason = reason;
        RecordModeration(rating, actor, RatingModerationStatuses.Clear, reason);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }

    private static string CleanReason(string? reason)
    {
        var clean = reason?.Trim();
        if (clean is not { Length: >= 3 and <= 1000 })
            throw new JobProblem(400, "A reason of 3 to 1000 characters is required.");
        return clean;
    }

    private void RecordModeration(JobRating rating, Guid actor, string previous, string reason)
        => db.JobRatingModeration.Add(new JobRatingModeration { ModerationId = Guid.NewGuid(),
            RatingId = rating.RatingId, ActorUserId = actor, PreviousStatus = previous,
            NewStatus = rating.ModerationStatus, Reason = reason,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime });

    private async Task<Guid> AdminAsync(CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        if (!actor.Admin) throw new JobProblem(403, "Admin access required.");
        return actor.Id;
    }

    public async Task<RatingPage<JobRating>> AdminListAsync(int page, int pageSize,
        string? status, CancellationToken ct)
    {
        _ = await AdminAsync(ct); ValidatePage(page, pageSize);
        if (status is not null && status is not (RatingModerationStatuses.Clear
            or RatingModerationStatuses.Reported or RatingModerationStatuses.Hidden))
            throw new JobProblem(400, "Invalid moderation status.");
        var query = db.JobRatings.AsNoTracking();
        if (status is not null) query = query.Where(x => x.ModerationStatus == status);
        var count = await query.LongCountAsync(ct);
        return new(await query.OrderByDescending(x => x.SubmittedAtUtc).ThenByDescending(x => x.RatingId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct), page, pageSize, count);
    }

    public async Task<RatingAdminDetail> AdminReadAsync(Guid id, CancellationToken ct)
    {
        _ = await AdminAsync(ct);
        var rating = await db.JobRatings.AsNoTracking().SingleOrDefaultAsync(x => x.RatingId == id, ct)
            ?? throw new JobProblem(404, "Rating not found.");
        var history = await db.JobRatingModeration.AsNoTracking().Where(x => x.RatingId == id)
            .OrderBy(x => x.CreatedAtUtc).ToArrayAsync(ct);
        return new(rating, history);
    }

    public async Task<RatingAdminDetail> ModerateAsync(Guid id, RatingModerationRequest request,
        CancellationToken ct)
    {
        var reason = CleanReason(request.Reason);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await AdminAsync(ct);
        var rating = await db.JobRatings.SingleOrDefaultAsync(x => x.RatingId == id, ct)
            ?? throw new JobProblem(404, "Rating not found.");
        var next = request.Hide ? RatingModerationStatuses.Hidden : RatingModerationStatuses.Clear;
        if (rating.ModerationStatus == next) throw new JobProblem(409, "Moderation status is unchanged.");
        var previous = rating.ModerationStatus;
        rating.ModerationStatus = next;
        RecordModeration(rating, admin, previous, reason);
        if (!request.Hide && rating.PublishedAtUtc is not null
            && !await db.Notifications.AnyAsync(x => x.UserId == rating.ReviewedUserId
                && x.NotificationType == NotificationType.NearFixRatingPublished
                && x.ReferenceId == rating.RatingId, ct))
            NotifyPublished(rating, ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return await AdminReadAsync(id, ct);
    }

    public async Task PublishDueAsync(int batchSize, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var threshold = now.AddHours(-48);
        var completedJobs = await db.Jobs.AsNoTracking().Include(x => x.Booking)
            .ThenInclude(x => x.Provider).Where(x => x.Status == JobStatuses.Completed
                && (!db.Notifications.Any(n => n.UserId == x.Booking.CustomerUserId
                    && n.NotificationType == NotificationType.NearFixRatingAvailable && n.ReferenceId == x.JobId)
                    || !db.Notifications.Any(n => n.UserId == x.Booking.Provider.UserId
                        && n.NotificationType == NotificationType.NearFixRatingAvailable && n.ReferenceId == x.JobId)
                    || (x.ConfirmedAtUtc ?? x.AdminVerifiedAtUtc ?? x.UpdatedAtUtc) <= threshold
                        && db.JobRatings.Any(r => r.JobId == x.JobId && r.PublishedAtUtc == null)
                    || db.JobRatings.Any(r => r.JobId == x.JobId && r.PublishedAtUtc == null
                        && r.Direction == RatingDirections.CustomerToProvider)))
            .OrderBy(x => x.UpdatedAtUtc).Take(Math.Clamp(batchSize, 1, 1000)).ToArrayAsync(ct);
        foreach (var job in completedJobs)
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var recipients = new[] { job.Booking.CustomerUserId, job.Booking.Provider.UserId };
            foreach (var recipient in recipients)
                if (!await db.Notifications.AnyAsync(x => x.UserId == recipient
                    && x.NotificationType == NotificationType.NearFixRatingAvailable
                    && x.ReferenceId == job.JobId, ct))
                    notifications.Stage(new(recipient, NotificationType.NearFixRatingAvailable, job.JobId), ct);
            // Customer ratings are public at once (also those submitted before that rule);
            // everything else waits 48 hours.
            var allDue = now >= CompletedAt(job).AddHours(48);
            {
                var due = await db.JobRatings.Where(x => x.JobId == job.JobId
                    && x.PublishedAtUtc == null
                    && (allDue || x.Direction == RatingDirections.CustomerToProvider)).ToArrayAsync(ct);
                foreach (var rating in due)
                {
                    rating.PublishedAtUtc = now;
                    NotifyPublished(rating, ct);
                }
            }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        }
    }

    private static void ValidatePage(int page, int size)
    {
        if (page is < 1 or > 1_000_000 || size is < 1 or > 100)
            throw new JobProblem(400, "Invalid page or page size.");
    }
}
