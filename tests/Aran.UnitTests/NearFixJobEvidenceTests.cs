using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.DTOs;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private JobEvidenceService Evidence(TimeProvider? clock = null)
    {
        var time = clock ?? TimeProvider.System;
        return new(_db, new ProviderAvailabilityStore(_db), new JobLifecycle(_db), _http,
            time, new NotificationService(_db, time, _http), new AuditLogService(_db, time));
    }

    private async Task<Guid> AdminAsync()
    {
        var admin = Guid.NewGuid(); var role = Guid.NewGuid();
        _db.Users.Add(new User { UserId = admin, LoginIdentifier = $"{admin}@example.test",
            NormalizedLoginIdentifier = $"{admin}@example.test", AccountStatus = "active" });
        _db.Roles.Add(new Role { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.UserRoles.Add(new UserRole { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        return admin;
    }

    private async Task<Job> StartedJobAsync()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value,
            true, null, default);
        return await _db.Jobs.SingleAsync(x => x.JobId == job.JobId);
    }

    [Fact]
    public async Task ArrivalEvidenceNeedsCustomerDecisionAndNeverGrantsTransportCharge()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        Actor(_providerUser);
        var evidence = Evidence();
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => evidence.ReportArrivalAsync(
            job.JobId, new(double.NaN, 0), default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => evidence.ReportArrivalAsync(
            job.JobId, new(null, null), default))).Status);
        var report = await evidence.ReportArrivalAsync(job.JobId, new(6.9271, 79.8612), default);
        Assert.Equal(ArrivalStatuses.Pending, report.Status);
        Assert.False((await _db.Bookings.SingleAsync()).ArrivalVerified);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => evidence.ReportArrivalAsync(
            job.JobId, new(6.9271, 79.8612), default))).Status);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => evidence.ReadArrivalAsync(
            job.JobId, default))).Status);
        Actor(_customer);
        Assert.Equal(ArrivalStatuses.Pending, (await evidence.ReadArrivalAsync(job.JobId, default)).Status);
        Assert.Equal(ArrivalStatuses.Confirmed, (await evidence.DecideArrivalAsync(job.JobId,
            new(report.ReportId, null), true, default)).Status);
        Assert.True((await _db.Bookings.SingleAsync()).ArrivalVerified);
        // Arrival confirmation never starts work, even with an approved quotation.
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await _db.StartWorkRequests.ToListAsync());
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => evidence.DecideArrivalAsync(
            job.JobId, new(report.ReportId, "Not here"), false, default))).Status);
        Assert.Null((await _db.Bookings.SingleAsync()).AgreedDistanceKm);
        Assert.False((await _db.Bookings.SingleAsync()).TransportChargeEligible);
    }

    [Fact]
    public async Task ConfirmedArrivalWithoutApprovedQuotationDoesNotStartWork()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        var quotation = await _db.Quotations.SingleAsync(x => x.JobId == job.JobId);
        quotation.Status = QuotationStatuses.AwaitingApproval;
        quotation.DecidedAtUtc = null;
        quotation.DecidedByUserId = null;
        await _db.SaveChangesAsync();
        Actor(_providerUser);
        var evidence = Evidence();
        var report = await evidence.ReportArrivalAsync(job.JobId, new(6.9271, 79.8612), default);
        Actor(_customer);
        Assert.Equal(ArrivalStatuses.Confirmed, (await evidence.DecideArrivalAsync(job.JobId,
            new(report.ReportId, null), true, default)).Status);
        Assert.True((await _db.Bookings.SingleAsync()).ArrivalVerified);
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task StartWorkRequiresConfirmedArrivalAndExplicitCustomerAuthorization()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            JobService().StartAsync(job.JobId, default))).Status);
        var report = await Evidence().ReportArrivalAsync(job.JobId, new(6.9271, 79.8612), default);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            JobService().StartAsync(job.JobId, default))).Status);
        Actor(_customer);
        await Evidence().DecideArrivalAsync(job.JobId, new(report.ReportId, null), true, default);
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.AsNoTracking().SingleAsync()).Status);
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Assert.Equal(JobStatuses.Pending, start.Status);
        Assert.Null((await _db.Jobs.AsNoTracking().SingleAsync()).StartedAtUtc);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            JobService().StartAsync(job.JobId, default))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => JobService().DecideStartAsync(
            job.JobId, start.ActiveStartRequestId!.Value, true, null, default))).Status);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => JobService().DecideStartAsync(
            job.JobId, start.ActiveStartRequestId!.Value, true, null, default))).Status);
        Actor(_customer);
        var started = await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value,
            true, null, default);
        Assert.Equal(JobStatuses.InProgress, started.Status);
        Assert.NotNull(started.StartedAtUtc);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => JobService().DecideStartAsync(
            job.JobId, start.ActiveStartRequestId!.Value, true, null, default))).Status);
        Assert.Single(await _db.JobStatusHistory.Where(x => x.JobId == job.JobId
            && x.NewStatus == JobStatuses.InProgress).ToListAsync());
    }

    [Fact]
    public async Task AssignedProviderCanReadArrivalButOthersCannot()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        Actor(_providerUser);
        var report = await Evidence().ReportArrivalAsync(job.JobId, new(6.9271, 79.8612), default);
        Assert.Equal(report.ReportId, (await Evidence().ReadArrivalAsync(job.JobId, default)).ReportId);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() =>
            Evidence().ReadArrivalAsync(job.JobId, default))).Status);
    }

    [Fact]
    public async Task CustomerDisputesArrivalWithoutVerification()
    {
        var job = await AcceptedJobAsync(confirmedArrival: false);
        Actor(_providerUser);
        var report = await Evidence().ReportArrivalAsync(job.JobId, new(6.92, 79.86), default);
        Actor(_customer);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().DecideArrivalAsync(
            job.JobId, new(report.ReportId, null), false, default))).Status);
        var disputed = await Evidence().DecideArrivalAsync(job.JobId,
            new(report.ReportId, "Provider is not here"), false, default);
        Assert.Equal(ArrivalStatuses.Disputed, disputed.Status);
        Assert.False((await _db.Bookings.SingleAsync()).ArrivalVerified);
    }

    [Fact]
    public async Task CompletionRejectionRecordsReasonAndAdminReviewWithoutAutoCompletion()
    {
        var admin = Guid.NewGuid(); var role = Guid.NewGuid();
        _db.Users.Add(new User { UserId = admin, LoginIdentifier = $"{admin}@example.test",
            NormalizedLoginIdentifier = $"{admin}@example.test", AccountStatus = "active" });
        _db.Roles.Add(new Role { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.UserRoles.Add(new UserRole { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        Actor(_customer);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().RejectCompletionAsync(
            job.JobId, null, default))).Status);
        var review = await Evidence().RejectCompletionAsync(job.JobId, "The work is unfinished", default);
        Assert.Equal(JobStatuses.Disputed, review.JobStatus);
        Assert.Equal("The work is unfinished", review.CustomerReason);
        Assert.Equal(2, await _db.Notifications.CountAsync(x => x.NotificationType ==
            NotificationType.NearFixCompletionRejected && x.ReferenceId == job.JobId
            && x.EventId == review.ReviewId));
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => JobService().ConfirmAsync(
            job.JobId, default))).Status);
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Equal(4, await _db.JobStatusHistory.CountAsync(x => x.JobId == job.JobId));
        Actor(admin);
        Assert.Contains(await Evidence().ReviewQueueAsync(default), x => x.JobId == job.JobId);
        var marked = await Evidence().MarkReviewedAsync(job.JobId, "Review requires follow-up", default);
        Assert.Equal(CompletionReviewStatuses.Reviewed, marked.Status);
        Assert.Equal(JobStatuses.Disputed, (await _db.Jobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task ApprovedStartTimingDefaultsAreTenAndFifteenMinutes()
    {
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        var request = await _db.StartWorkRequests.SingleAsync(x => x.RequestId == start.ActiveStartRequestId);
        Assert.Equal(request.CreatedAtUtc.AddMinutes(10), request.ReminderAtUtc);
        Assert.Equal(request.CreatedAtUtc.AddMinutes(15), request.ExpiresAtUtc);
        Assert.Equal(30, new NearFixLifecycleOptions().ServiceReminderBeforeMinutes);
        Assert.True(new NearFixLifecycleOptions().Enabled);
    }

    [Fact]
    public async Task AdminCanOpenReviewForUnconfirmedCompletionWithoutCompletingJob()
    {
        var admin = Guid.NewGuid(); var role = Guid.NewGuid();
        _db.Users.Add(new User { UserId = admin, LoginIdentifier = $"{admin}@example.test",
            NormalizedLoginIdentifier = $"{admin}@example.test", AccountStatus = "active" });
        _db.Roles.Add(new Role { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.UserRoles.Add(new UserRole { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        var job = await AcceptedJobAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        Actor(admin);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            Evidence().OpenNoConfirmationReviewAsync(job.JobId, default))).Status);
        var completion = await _db.Jobs.SingleAsync(x => x.JobId == job.JobId);
        var due = new FixedClock(new DateTimeOffset(completion.WorkCompletedAtUtc!.Value.AddMinutes(30)));
        var review = await Evidence(due).OpenNoConfirmationReviewAsync(job.JobId, default);
        Assert.Equal(CompletionReviewSources.NoConfirmation, review.Source);
        Assert.Equal(review.ReviewId, (await Evidence(due).OpenNoConfirmationReviewAsync(job.JobId, default)).ReviewId);
        Assert.Equal(JobStatuses.AwaitingConfirmation, (await _db.Jobs.SingleAsync()).Status);
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Actor(_customer);
        var rejection = await Evidence(new FixedClock(new DateTimeOffset(
            completion.WorkCompletedAtUtc.Value.AddMinutes(31)))).RejectCompletionAsync(
            job.JobId, "Work remains incomplete", default);
        Assert.Equal(CompletionReviewSources.CustomerRejection, rejection.Source);
        Assert.Equal(2, await _db.CompletionReviews.CountAsync(x => x.JobId == job.JobId));
        Actor(admin);
        Assert.Equal(rejection.ReviewId, (await Evidence().ReadReviewAsync(job.JobId, default)).ReviewId);
    }

    [Fact]
    public async Task ScheduledReminderStartsThirtyMinutesBeforeServiceAndIsIdempotentForBoth()
    {
        var job = await AcceptedJobAsync();
        var now = DateTimeOffset.UtcNow;
        var booking = await _db.Bookings.SingleAsync(x => x.BookingId == job.BookingId);
        booking.PreferredAtUtc = now.UtcDateTime.AddMinutes(31);
        await _db.SaveChangesAsync();
        async Task Process(DateTimeOffset at)
        {
            var clock = new FixedClock(at);
            await new NearFixLifecycleProcessor(_db, new ProviderAvailabilityStore(_db),
                new NotificationService(_db, clock, _http), clock,
                Options.Create(new NearFixLifecycleOptions())).ProcessBatchAsync(default);
        }
        await Process(now);
        Assert.Empty(await _db.Notifications.Where(x => x.NotificationType ==
            NotificationType.NearFixServiceReminder).ToArrayAsync());
        await Process(now.AddMinutes(1));
        await Process(now.AddMinutes(1));
        var reminders = await _db.Notifications.Where(x => x.NotificationType ==
            NotificationType.NearFixServiceReminder).ToArrayAsync();
        Assert.Equal(2, reminders.Length);
        Assert.Contains(reminders, x => x.UserId == _customer);
        Assert.Contains(reminders, x => x.UserId == _providerUser);
    }

    [Fact]
    public async Task ApprovedStartReminderAndExpiryProcessOnceAndBlockLateApproval()
    {
        var job = await AcceptedJobAsync();
        var now = DateTimeOffset.UtcNow;
        Actor(_providerUser);
        var start = await new JobService(_db, new ProviderAvailabilityStore(_db),
            new JobLifecycle(_db), _http, new FixedClock(now)).StartAsync(job.JobId, default);
        async Task Process(DateTimeOffset at)
        {
            var clock = new FixedClock(at);
            await new NearFixLifecycleProcessor(_db, new ProviderAvailabilityStore(_db),
                new NotificationService(_db, clock, _http), clock,
                Options.Create(new NearFixLifecycleOptions())).ProcessBatchAsync(default);
        }
        await Process(now.AddMinutes(10));
        await Process(now.AddMinutes(10));
        Assert.Equal(1, await _db.Notifications.CountAsync(x => x.NotificationType ==
            NotificationType.NearFixStartReminder && x.UserId == _customer));
        await Process(now.AddMinutes(15));
        await Process(now.AddMinutes(15));
        Assert.Equal(StartWorkRequestStatuses.Expired,
            (await _db.StartWorkRequests.SingleAsync(x => x.RequestId == start.ActiveStartRequestId)).Status);
        Actor(_customer);
        var late = new JobService(_db, new ProviderAvailabilityStore(_db),
            new JobLifecycle(_db), _http, new FixedClock(now.AddMinutes(10)));
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => late.DecideStartAsync(
            job.JobId, start.ActiveStartRequestId!.Value, true, null, default))).Status);
        Assert.Equal(JobStatuses.Pending, (await _db.Jobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task CompletionTimeoutEscalatesOnceAtTenMinutesWithoutClosingJob()
    {
        var admin = await AdminAsync();
        var job = await StartedJobAsync();
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        var completedAt = (await _db.Jobs.SingleAsync()).WorkCompletedAtUtc!.Value;
        async Task Process(DateTime at)
        {
            var clock = new FixedClock(new DateTimeOffset(at));
            await new NearFixLifecycleProcessor(_db, new ProviderAvailabilityStore(_db),
                new NotificationService(_db, clock, _http), clock,
                Options.Create(new NearFixLifecycleOptions())).ProcessBatchAsync(default);
        }
        await Process(completedAt.AddMinutes(10).AddTicks(-1));
        Assert.Empty(await _db.CompletionReviews.ToArrayAsync());
        await Process(completedAt.AddMinutes(10));
        await Process(completedAt.AddMinutes(11));
        Assert.Single(await _db.CompletionReviews.ToArrayAsync());
        Assert.Equal(1, await _db.Notifications.CountAsync(x => x.UserId == admin
            && x.NotificationType == NotificationType.NearFixCompletionReviewDue));
        Assert.Equal(JobStatuses.AwaitingConfirmation, (await _db.Jobs.SingleAsync()).Status);
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
    }

    [Fact]
    public async Task CustomerIssueCanBeResumedAndAdminMayVerifyCompletionWithEvidence()
    {
        var admin = await AdminAsync();
        var job = await StartedJobAsync();
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().ReportIssueAsync(
            job.JobId, new(JobIssueCategories.ProviderLeft, "Provider left the site"), default))).Status);
        Actor(_customer);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().ReportIssueAsync(
            job.JobId, new(JobIssueCategories.Other, " "), default))).Status);
        var issue = await Evidence().ReportIssueAsync(job.JobId,
            new(JobIssueCategories.ProviderLeft, "Provider left the site"), default);
        Assert.Equal(JobStatuses.Disputed, issue.JobStatus);
        Assert.Equal(2, await _db.Notifications.CountAsync(x => x.NotificationType ==
            NotificationType.NearFixIssueReported && x.ReferenceId == job.JobId
            && x.EventId == issue.IssueId));
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().ReportIssueAsync(
            job.JobId, new(JobIssueCategories.Other, "Again"), default))).Status);
        Actor(admin);
        var queueItem = Assert.Single(await Evidence().ReviewQueueAsync(default));
        Assert.Null(queueItem.WorkCompletedAtUtc);
        var caseFile = await Evidence().ReadCaseAsync(job.JobId, default);
        Assert.Single(caseFile.Issues);
        Assert.Equal(_customer, caseFile.CustomerUserId);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().ResolveAsync(
            job.JobId, new(JobResolutionOutcomes.VerifiedCompletion, null, "Evidence"), default))).Status);
        var resumed = await Evidence().ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.ResumeWork, "Provider agreed to continue", null), default);
        Assert.Equal(JobStatuses.InProgress, resumed.JobStatus);
        Assert.Equal(job.JobId, (await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Actor(_customer);
        await Evidence().ReportIssueAsync(job.JobId,
            new(JobIssueCategories.WorkIncomplete, "Still incomplete"), default);
        Actor(admin);
        var completed = await Evidence().ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.VerifiedCompletion, "Work verified by Admin",
                "Reviewed issue report and provider completion evidence"), default);
        Assert.Equal(JobStatuses.Completed, completed.JobStatus);
        Assert.Null((await _db.Jobs.SingleAsync()).ConfirmedAtUtc);
        Assert.Equal(admin, (await _db.Jobs.SingleAsync()).AdminVerifiedByUserId);
        Assert.Null((await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Equal(2, await _db.JobIssues.CountAsync());
        Assert.Equal(2, await _db.JobResolutions.CountAsync());
        Assert.Equal(2, await _db.AuditLogs.CountAsync(x => x.EntityType == AuditEntityType.JobResolution));
    }

    [Fact]
    public async Task AdminTerminationClosesIncompleteWorkAndPreservesBookingHistory()
    {
        var admin = await AdminAsync();
        var job = await StartedJobAsync();
        Actor(_customer);
        await Evidence().ReportIssueAsync(job.JobId,
            new(JobIssueCategories.ProviderNotResponding, "Provider is not responding"), default);
        Actor(admin);
        var investigating = await Evidence().ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.ContinueInvestigation, "Reviewing customer evidence", null), default);
        Assert.Equal(JobStatuses.Disputed, investigating.JobStatus);
        var terminated = await Evidence().ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.TerminateIncomplete, "Provider abandoned work", null), default);
        Assert.Equal(JobStatuses.Terminated, terminated.JobStatus);
        Assert.Equal(BookingStatuses.Terminated, terminated.BookingStatus);
        Assert.False((await _db.Bookings.SingleAsync()).TransportChargeEligible);
        Assert.Null((await _db.Bookings.SingleAsync()).AgreedTransportChargeLkr);
        Assert.Null((await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
        Assert.Contains(await _db.BookingStatusHistory.ToArrayAsync(), x => x.NewStatus == BookingStatuses.Terminated);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => Evidence().ResolveAsync(
            job.JobId, new(JobResolutionOutcomes.TerminateIncomplete, "Again", null), default))).Status);
        Actor(_providerUser);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => JobService().CompleteAsync(
            job.JobId, default))).Status);
    }

    [Fact]
    public async Task AdminVerificationAfterTimeoutCannotBeCustomerConfirmedAgain()
    {
        var admin = await AdminAsync();
        var job = await StartedJobAsync();
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        var completedAt = (await _db.Jobs.SingleAsync()).WorkCompletedAtUtc!.Value;
        var due = new FixedClock(new DateTimeOffset(completedAt.AddMinutes(30)));
        Actor(admin);
        await Evidence(due).OpenNoConfirmationReviewAsync(job.JobId, default);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => Evidence(due).ResolveAsync(
            job.JobId, new(JobResolutionOutcomes.VerifiedCompletion, "Admin verified work", null),
            default))).Status);
        var verified = await Evidence(due).ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.VerifiedCompletion, "Admin verified work",
                "Reviewed completion submission and customer response record"), default);
        Assert.Equal(JobStatuses.Completed, verified.JobStatus);
        Assert.Null((await _db.Jobs.SingleAsync()).ConfirmedAtUtc);
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => JobService().ConfirmAsync(
            job.JobId, default))).Status);
        Assert.Null((await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
    }

    [Fact]
    public async Task AdminCanTerminateIncompleteWorkAfterCompletionTimeoutReview()
    {
        var admin = await AdminAsync();
        var job = await StartedJobAsync();
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        var completedAt = (await _db.Jobs.SingleAsync()).WorkCompletedAtUtc!.Value;
        var due = new FixedClock(new DateTimeOffset(completedAt.AddMinutes(30)));
        Actor(admin);
        await Evidence(due).OpenNoConfirmationReviewAsync(job.JobId, default);
        var closed = await Evidence(due).ResolveAsync(job.JobId,
            new(JobResolutionOutcomes.TerminateIncomplete,
                "Admin found the submitted work incomplete", "Reviewed completion evidence"), default);
        Assert.Equal(JobStatuses.Terminated, closed.JobStatus);
        Assert.Equal(BookingStatuses.Terminated, closed.BookingStatus);
        Assert.Null((await new BookingJobState(_db).ReadAsync(_provider)).ActiveJobId);
    }
}
