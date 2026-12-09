using System.Data;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class NearFixLifecycleOptions
{
    public bool Enabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 60;
    public int BatchSize { get; set; } = 100;
    public int? ServiceReminderBeforeMinutes { get; set; } = 30;
}

public sealed class NearFixLifecycleProcessor(AranDbContext db, ProviderAvailabilityStore providers,
    NotificationService notifications, TimeProvider clock, IOptions<NearFixLifecycleOptions> options,
    JobRatingService? ratings = null)
{
    public async Task ProcessBatchAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var batch = Math.Clamp(options.Value.BatchSize, 1, 1000);
        var bookingIds = await db.Bookings.AsNoTracking()
            .Where(x => x.Status == BookingStatuses.Pending && x.CreatedAtUtc <= now.AddHours(-24)
                || x.Status == BookingStatuses.Accepted && x.CancellationReminderAtUtc <= now
                    && x.CancellationReminderSentAtUtc == null && x.CancellationDeadlineAtUtc > now)
            .OrderBy(x => x.CreatedAtUtc).Select(x => x.BookingId).Take(batch).ToArrayAsync(ct);
        foreach (var id in bookingIds) await ProcessBookingAsync(id, ct);

        var requestIds = await db.StartWorkRequests.AsNoTracking()
            .Where(x => x.Status == StartWorkRequestStatuses.Pending
                && (x.ExpiresAtUtc <= now || x.ReminderAtUtc <= now && x.ReminderSentAtUtc == null))
            .OrderBy(x => x.CreatedAtUtc).Select(x => x.RequestId).Take(batch).ToArrayAsync(ct);
        foreach (var id in requestIds) await ProcessRequestAsync(id, ct);

        var completionIds = await db.Jobs.AsNoTracking()
            .Where(x => x.Status == JobStatuses.AwaitingConfirmation
                && x.WorkCompletedAtUtc <= now.AddMinutes(-30)
                && !db.CompletionReviews.Any(r => r.JobId == x.JobId
                    && r.Source == CompletionReviewSources.NoConfirmation
                    && r.CreatedAtUtc >= x.WorkCompletedAtUtc))
            .OrderBy(x => x.WorkCompletedAtUtc).Select(x => x.JobId).Take(batch).ToArrayAsync(ct);
        foreach (var id in completionIds) await ProcessCompletionAsync(id, ct);

        var arrivalIds = await db.ArrivalReports.AsNoTracking()
            .Where(x => x.ReportedAtUtc <= now.AddHours(-1))
            .OrderBy(x => x.ReportedAtUtc).Select(x => x.ReportId).Take(batch).ToArrayAsync(ct);
        foreach (var id in arrivalIds) await ProcessArrivalFollowUpAsync(id, ct);

        if (options.Value.ServiceReminderBeforeMinutes is int minutes and > 0 and <= 1440)
        {
            var scheduled = await db.Bookings.AsNoTracking()
                .Where(x => x.Status == BookingStatuses.Accepted && x.BookingType != BookingTypes.Instant
                    && x.PreferredAtUtc > now && x.PreferredAtUtc <= now.AddMinutes(minutes))
                .OrderBy(x => x.PreferredAtUtc).Select(x => x.BookingId).Take(batch).ToArrayAsync(ct);
            foreach (var id in scheduled) await ProcessServiceReminderAsync(id, ct);
        }
        if (ratings is not null) await ratings.PublishDueAsync(batch, ct);
    }

    private async Task ProcessBookingAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await db.Bookings.Include(x => x.Provider).SingleOrDefaultAsync(x => x.BookingId == id, ct);
        if (booking is null) return;
        _ = await providers.LockAsync(booking.ProviderId, ct);
        await db.Entry(booking).ReloadAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (booking.Status == BookingStatuses.Pending && booking.CreatedAtUtc <= now.AddHours(-24))
        {
            booking.Status = BookingStatuses.Expired;
            booking.Reason = "Pending request expired after 24 hours.";
            booking.ExpiredAtUtc = booking.UpdatedAtUtc = now;
            db.BookingStatusHistory.Add(new BookingStatusHistory { HistoryId = Guid.NewGuid(),
                BookingId = id, PreviousStatus = BookingStatuses.Pending, NewStatus = BookingStatuses.Expired,
                Reason = booking.Reason, CreatedAtUtc = now });
            notifications.Stage(new(booking.CustomerUserId, NotificationType.NearFixBookingExpired, id), ct);
            notifications.Stage(new(booking.Provider.UserId, NotificationType.NearFixBookingExpired, id), ct);
        }
        else if (booking.Status == BookingStatuses.Accepted
            && booking.CancellationReminderAtUtc <= now && booking.CancellationDeadlineAtUtc > now
            && booking.CancellationReminderSentAtUtc is null)
        {
            booking.CancellationReminderSentAtUtc = now;
            notifications.Stage(new(booking.CustomerUserId,
                NotificationType.NearFixCancellationDeadlineReminder, id), ct);
        }
        else return;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }

    private async Task ProcessRequestAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var request = await db.StartWorkRequests.Include(x => x.Job).ThenInclude(x => x.Booking)
            .ThenInclude(x => x.Provider).SingleOrDefaultAsync(x => x.RequestId == id, ct);
        if (request is null) return;
        _ = await providers.LockAsync(request.Job.ProviderId, ct);
        await db.Entry(request).ReloadAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.Status != StartWorkRequestStatuses.Pending) return;
        if (request.ExpiresAtUtc <= now)
        {
            request.Status = StartWorkRequestStatuses.Expired;
            request.UpdatedAtUtc = now;
            db.StartWorkRequestHistory.Add(new StartWorkRequestHistory { HistoryId = Guid.NewGuid(),
                RequestId = id, PreviousStatus = StartWorkRequestStatuses.Pending,
                NewStatus = StartWorkRequestStatuses.Expired, CreatedAtUtc = now });
            notifications.Stage(new(request.Job.Booking.CustomerUserId, NotificationType.NearFixStartExpired, id), ct);
            notifications.Stage(new(request.Job.Booking.Provider.UserId, NotificationType.NearFixStartExpired, id), ct);
        }
        else if (request.ReminderAtUtc <= now && request.ReminderSentAtUtc is null)
        {
            request.ReminderSentAtUtc = now;
            notifications.Stage(new(request.Job.Booking.CustomerUserId, NotificationType.NearFixStartReminder, id), ct);
        }
        else return;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }

    private async Task ProcessServiceReminderAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await db.Bookings.Include(x => x.Provider).SingleOrDefaultAsync(x => x.BookingId == id, ct);
        if (booking is null) return;
        _ = await providers.LockAsync(booking.ProviderId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (booking.Status != BookingStatuses.Accepted || booking.PreferredAtUtc <= now) return;
        foreach (var recipient in new[] { booking.CustomerUserId, booking.Provider.UserId })
            if (!await db.Notifications.AnyAsync(x => x.UserId == recipient
                && x.NotificationType == NotificationType.NearFixServiceReminder && x.ReferenceId == id, ct))
                notifications.Stage(new(recipient, NotificationType.NearFixServiceReminder, id), ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }

    private async Task ProcessArrivalFollowUpAsync(Guid reportId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var report = await db.ArrivalReports
            .Include(x => x.Job).ThenInclude(x => x.Booking).ThenInclude(x => x.Provider)
            .SingleOrDefaultAsync(x => x.ReportId == reportId, ct);
        if (report is null) return;
        _ = await providers.LockAsync(report.Job.ProviderId, ct);
        await db.Entry(report).ReloadAsync(ct);

        var job = report.Job;
        if (job.Status is not (JobStatuses.Pending or JobStatuses.InProgress)
            || job.Booking.Status != BookingStatuses.Accepted
            || job.Status == JobStatuses.Cancelled
            || await db.StartWorkRequests.AnyAsync(x =>
                x.JobId == job.JobId &&
                (x.Status == StartWorkRequestStatuses.Pending ||
                 x.Status == StartWorkRequestStatuses.Approved), ct))
        {
            await tx.CommitAsync(ct);
            return;
        }

        var providerUserId = job.Booking.Provider.UserId;
        var eventId = report.ReportId;
        var existing = await db.Notifications.AsNoTracking().AnyAsync(x =>
            x.UserId == providerUserId &&
            x.NotificationType == NotificationType.NearFixStartReminder &&
            x.EventId == eventId, ct);
        if (!existing)
        {
            notifications.Stage(new(
                providerUserId,
                NotificationType.NearFixStartReminder,
                job.JobId,
                eventId), ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ProcessCompletionAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await db.Jobs.SingleOrDefaultAsync(x => x.JobId == id, ct);
        if (job is null) return;
        _ = await providers.LockAsync(job.ProviderId, ct);
        await db.Entry(job).ReloadAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (job.Status != JobStatuses.AwaitingConfirmation
            || job.WorkCompletedAtUtc is not DateTime completedAt
            || now < completedAt.AddMinutes(30)
            || await db.CompletionReviews.AnyAsync(x => x.JobId == id
                && x.Source == CompletionReviewSources.NoConfirmation
                && x.CreatedAtUtc >= completedAt, ct)) return;
        var review = new CompletionReview { ReviewId = Guid.NewGuid(), JobId = id,
            Source = CompletionReviewSources.NoConfirmation, CreatedAtUtc = now };
        db.CompletionReviews.Add(review);
        var admins = await db.UserRoles.AsNoTracking().Where(x => x.Role.RoleCode == "admin"
            && x.Role.Scope == "shared" && x.User.AccountStatus == "active")
            .Select(x => x.UserId).Distinct().ToArrayAsync(ct);
        foreach (var admin in admins)
            notifications.Stage(new(admin, NotificationType.NearFixCompletionReviewDue,
                job.JobId, review.ReviewId), ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}

public sealed class NearFixLifecycleWorker(IServiceScopeFactory scopes, IOptions<NearFixLifecycleOptions> options,
    IHostEnvironment environment, TimeProvider clock, ILogger<NearFixLifecycleWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !environment.IsProduction()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(
            Math.Clamp(options.Value.PollIntervalSeconds, 15, 86400)), clock);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<NearFixLifecycleProcessor>()
                    .ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("NearFix lifecycle batch deferred ({ErrorType}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
