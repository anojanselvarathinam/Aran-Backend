using System.Security.Claims;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private NearFixComplaintService ComplaintService() => new(_db, _http, TimeProvider.System,
        new NotificationService(_db, TimeProvider.System, _http),
        new AuditLogService(_db, TimeProvider.System));

    private async Task<Guid> AddComplaintAdminAsync()
    {
        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Users.Add(new User { UserId = admin, LoginIdentifier = $"{admin}@example.test",
            NormalizedLoginIdentifier = $"{admin}@example.test", AccountStatus = "active" });
        _db.Roles.Add(new Role { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.UserRoles.Add(new UserRole { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        return admin;
    }

    [Fact]
    public async Task GeneralComplaintIsOwnedIdempotentAndDoesNotRequireJob()
    {
        var admin = await AddComplaintAdminAsync();
        var service = ComplaintService();
        Actor(_customer);
        var request = new ComplaintSubmitRequest(Guid.NewGuid(), ComplaintCategories.TechnicalIssue,
            "The application does not load", null, null, null);
        var first = await service.SubmitAsync(request, default);
        var retry = await service.SubmitAsync(request, default);
        Assert.Equal(first.ComplaintId, retry.ComplaintId);
        Assert.Equal(ComplaintStatuses.Pending, first.Status);
        Assert.Equal(ComplaintRoles.Customer, first.ComplainantRole);
        Assert.Null(first.JobId);
        Assert.Single((await service.MyListAsync(1, 20, default)).Items);
        Assert.Single(await service.MyHistoryAsync(first.ComplaintId, default));
        Assert.Single(await _db.Notifications.Where(x => x.UserId == admin).ToArrayAsync());
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(
            request with { Description = "Different complaint" }, default))).Status);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.MyReadAsync(first.ComplaintId, default))).Status);
        Assert.Empty((await service.MyListAsync(1, 20, default)).Items);
    }

    [Fact]
    public async Task ProviderCommissionComplaintRequiresPersistedProviderRole()
    {
        var service = ComplaintService();
        var request = new ComplaintSubmitRequest(Guid.NewGuid(), ComplaintCategories.CommissionIssue,
            "Commission appears incorrect", null, null, null);
        Actor(_customer);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(request, default))).Status);
        Actor(_providerUser);
        var result = await service.SubmitAsync(request, default);
        Assert.Equal(ComplaintRoles.Provider, result.ComplainantRole);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(request with
        { IdempotencyKey = Guid.NewGuid(), Category = "Invalid" }, default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(request with
        { IdempotencyKey = Guid.NewGuid(), Description = " " }, default))).Status);
    }

    [Fact]
    public async Task JobAndRelatedRecordRequireOwnershipAndExistingReport()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = ComplaintService();
        var request = new ComplaintSubmitRequest(Guid.NewGuid(), ComplaintCategories.PaymentIssue,
            "Payment was not recorded", job.JobId, null, null);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(request, default))).Status);
        Actor(_customer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.SubmitAsync(request with
        { RelatedRatingId = Guid.NewGuid() }, default))).Status);
        var row = await service.SubmitAsync(request, default);
        Assert.Equal(job.JobId, row.JobId);
        Assert.Equal(JobStatuses.Completed, (await _db.Jobs.SingleAsync(x => x.JobId == job.JobId)).Status);
        Assert.Empty(await _db.JobPayments.ToArrayAsync());
        Assert.Empty(await _db.CommissionAllocations.ToArrayAsync());
    }

    [Fact]
    public async Task ReportedRatingCanBeReferencedOnlyByItsReporter()
    {
        var job = await PaidReadyJobAsync(5000m);
        Actor(_customer);
        var rating = await RatingService().SubmitAsync(job.JobId, new(5, "Good work"), default);
        Actor(_providerUser);
        await RatingService().SubmitAsync(job.JobId, new(4, null), default);
        await RatingService().ReportAsync(job.JobId, rating.RatingId,
            new("Review contains private information"), default);
        var request = new ComplaintSubmitRequest(Guid.NewGuid(), ComplaintCategories.UserBehaviour,
            "Please inspect the reported review", job.JobId, null, rating.RatingId);
        var linked = await ComplaintService().SubmitAsync(request, default);
        Assert.Equal(rating.RatingId, linked.RelatedRatingId);
        Actor(_customer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => ComplaintService().SubmitAsync(
            request with { IdempotencyKey = Guid.NewGuid() }, default))).Status);
    }

    [Fact]
    public async Task AdminTransitionsKeepPrivateReasonAndDoNotAlterFinancialOrJobState()
    {
        var job = await PaidReadyJobAsync(5000m);
        var admin = await AddComplaintAdminAsync();
        var service = ComplaintService();
        Actor(_customer);
        var submitted = await service.SubmitAsync(new(Guid.NewGuid(), ComplaintCategories.PaymentIssue,
            "Card payment remains pending", job.JobId, null, null), default);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.AdminReadAsync(submitted.ComplaintId, default))).Status);
        Actor(admin);
        Assert.Single((await service.AdminListAsync(1, 20, ComplaintStatuses.Pending,
            ComplaintCategories.PaymentIssue, ComplaintRoles.Customer, default)).Items);
        var underReview = await service.TransitionAsync(submitted.ComplaintId, ComplaintStatuses.UnderReview, null, default);
        Assert.Equal(2, underReview.History.Length);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.TransitionAsync(submitted.ComplaintId, ComplaintStatuses.UnderReview, null, default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() => service.TransitionAsync(
            submitted.ComplaintId, ComplaintStatuses.Resolved, new(" ", "We reviewed it"), default))).Status);
        var resolved = await service.TransitionAsync(submitted.ComplaintId, ComplaintStatuses.Resolved,
            new("Internal payment investigation completed", "We reviewed your payment report"), default);
        Assert.Equal(3, resolved.History.Length);
        Assert.Equal(admin, resolved.History.Last().ActorUserId);
        Assert.Equal("Internal payment investigation completed", resolved.History.Last().AdminReason);
        Assert.Equal(2, await _db.AuditLogs.CountAsync(x => x.EntityId == submitted.ComplaintId));
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.TransitionAsync(
            submitted.ComplaintId, ComplaintStatuses.Rejected,
            new("Already resolved", "Already resolved"), default))).Status);
        Actor(_customer);
        Assert.Equal("We reviewed your payment report",
            (await service.MyReadAsync(submitted.ComplaintId, default)).FinalResponse);
        var history = await service.MyHistoryAsync(submitted.ComplaintId, default);
        Assert.Equal(3, history.Length);
        Assert.DoesNotContain(history, x => x.UserResponse == "Internal payment investigation completed");
        Assert.Equal(JobStatuses.Completed, (await _db.Jobs.SingleAsync(x => x.JobId == job.JobId)).Status);
        Assert.Empty(await _db.JobPayments.ToArrayAsync());
        Assert.Empty(await _db.CommissionAllocations.ToArrayAsync());
        Assert.Equal(3, await _db.Notifications.CountAsync(x => x.UserId == _customer
            && x.ReferenceId == submitted.ComplaintId || x.UserId == admin && x.ReferenceId == submitted.ComplaintId));
    }

    [Fact]
    public async Task RejectionIsTerminalAndHistoryIsAppendOnly()
    {
        var admin = await AddComplaintAdminAsync();
        var service = ComplaintService();
        Actor(_providerUser);
        var submitted = await service.SubmitAsync(new(Guid.NewGuid(), ComplaintCategories.AccountIssue,
            "Provider profile access problem", null, null, null), default);
        Actor(admin);
        await service.TransitionAsync(submitted.ComplaintId, ComplaintStatuses.UnderReview, null, default);
        var rejected = await service.TransitionAsync(submitted.ComplaintId, ComplaintStatuses.Rejected,
            new("Account reviewed and request unsupported", "We could not confirm the reported issue"), default);
        Assert.Equal(ComplaintStatuses.Rejected, rejected.Complaint.Status);
        var entry = await _db.NearFixComplaintHistory.FirstAsync(x => x.ComplaintId == submitted.ComplaintId);
        entry.NewStatus = ComplaintStatuses.Resolved;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task ConcurrentAdminDecisionsHaveOneTerminalOutcome()
    {
        var admin = await AddComplaintAdminAsync();
        Actor(_customer);
        var submitted = await ComplaintService().SubmitAsync(new(Guid.NewGuid(), ComplaintCategories.Other,
            "Please investigate this matter", null, null, null), default);
        Actor(admin);
        await ComplaintService().TransitionAsync(submitted.ComplaintId, ComplaintStatuses.UnderReview, null, default);
        using var source = new SqliteConnection($"Data Source=complaint_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        source.Open(); SqliteTestCompatibility.Register(source);
        _connection.BackupDatabase(source);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> DecideAsync(string next)
        {
            using var connection = new SqliteConnection(source.ConnectionString);
            await connection.OpenAsync(); SqliteTestCompatibility.Register(connection);
            await using var attemptDb = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
                .UseSqlite(connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User =
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", admin.ToString())], "test")) } };
            var service = new NearFixComplaintService(attemptDb, http, TimeProvider.System,
                new NotificationService(attemptDb, TimeProvider.System, http),
                new AuditLogService(attemptDb, TimeProvider.System));
            await gate.Task;
            try
            {
                await service.TransitionAsync(submitted.ComplaintId, next,
                    new("Reviewed the case and records", "Your case has been reviewed"), default);
                return true;
            }
            catch (Exception error) when (error is JobProblem or DbUpdateException or SqliteException)
            { return false; }
        }
        var first = DecideAsync(ComplaintStatuses.Resolved);
        var second = DecideAsync(ComplaintStatuses.Rejected);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, x => x);
        await using var check = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(source).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        Assert.Equal(3, await check.NearFixComplaintHistory.CountAsync(x => x.ComplaintId == submitted.ComplaintId));
        Assert.Contains((await check.NearFixComplaints.SingleAsync(x => x.ComplaintId == submitted.ComplaintId)).Status,
            new[] { ComplaintStatuses.Resolved, ComplaintStatuses.Rejected });
    }
}
