using System.Security.Claims;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private JobRatingService RatingService() => new(_db, _http, TimeProvider.System,
        new NotificationService(_db, TimeProvider.System, _http));

    [Fact]
    public async Task CustomerRatingIsPublishedToTheProviderImmediately()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = RatingService();
        Actor(_customer);
        var customer = await service.SubmitAsync(job.JobId, new(5, "Excellent work"), default);
        Assert.NotNull(customer.PublishedAtUtc);
        Assert.Single(await service.JobReviewsAsync(job.JobId, default));
        Assert.Equal(5m, (await service.ProviderSummaryAsync(_provider, default)).AverageRating);
        Actor(_providerUser);
        Assert.Single(await service.JobReviewsAsync(job.JobId, default));
        var provider = await service.SubmitAsync(job.JobId, new(4, null), default);
        Assert.NotNull(provider.PublishedAtUtc);
        Assert.Equal(2, (await service.JobReviewsAsync(job.JobId, default)).Length);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.SubmitAsync(job.JobId, new(1, "Again"), default))).Status);
        var summary = await service.ProviderSummaryAsync(_provider, default);
        Assert.Equal(5m, summary.AverageRating);
        Assert.Equal(1, summary.FiveStars);
        Assert.Equal(1, summary.PublishedCount);
        var customerSummary = await service.CustomerSummaryAsync(job.JobId, default);
        Assert.Equal(4m, customerSummary.AverageRating);
        Assert.Equal(1, customerSummary.FourStars);
        Assert.Equal("Excellent work", Assert.Single((await service.ProviderReviewsAsync(_provider, 1, 20, default)).Items).ReviewText);
    }

    [Fact]
    public async Task FortyEightHourPublicationIsIdempotentAndSendsSafeNotifications()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = RatingService();
        Actor(_providerUser);
        await service.SubmitAsync(job.JobId, new(3, "Private until due"), default);
        Assert.Null((await _db.JobRatings.SingleAsync()).PublishedAtUtc);
        await service.PublishDueAsync(100, default);
        Assert.Null((await _db.JobRatings.SingleAsync()).PublishedAtUtc);
        var later = new JobRatingService(_db, _http,
            new ShiftedRatingClock(DateTimeOffset.UtcNow.AddHours(49)),
            new NotificationService(_db, TimeProvider.System, _http));
        await later.PublishDueAsync(100, default);
        Assert.NotNull((await _db.JobRatings.SingleAsync()).PublishedAtUtc);
        var count = await _db.Notifications.CountAsync();
        await later.PublishDueAsync(100, default);
        Assert.Equal(count, await _db.Notifications.CountAsync());
        Assert.Equal(3m, (await service.CustomerSummaryAsync(job.JobId, default)).AverageRating);
        Actor(_customer);
        var late = await later.SubmitAsync(job.JobId, new(5, null), default);
        Assert.NotNull(late.PublishedAtUtc);
    }

    [Fact]
    public async Task CustomerRatingSubmittedBeforeTheRuleChangeIsPublishedWithoutWaiting()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = RatingService();
        Actor(_customer);
        await service.SubmitAsync(job.JobId, new(4, "Waiting"), default);
        var stored = await _db.JobRatings.SingleAsync();
        // As stored before this rule: unpublished, so no published notification yet.
        stored.PublishedAtUtc = null;
        _db.Notifications.RemoveRange(_db.Notifications.Where(x =>
            x.NotificationType == NotificationType.NearFixRatingPublished));
        await _db.SaveChangesAsync();
        await service.PublishDueAsync(100, default);
        Assert.NotNull((await _db.JobRatings.AsNoTracking().SingleAsync()).PublishedAtUtc);
        Assert.Equal(4m, (await service.ProviderSummaryAsync(_provider, default)).AverageRating);
    }

    [Fact]
    public async Task OnlyCompletedParticipantsCanSubmitValidDistinctRatings()
    {
        var pending = await AcceptedJobAsync();
        var service = RatingService();
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.SubmitAsync(pending.JobId, new(5, null), default))).Status);
        Actor(_providerUser);
        var start = await JobService().StartAsync(pending.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(pending.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await JobService().CompleteAsync(pending.JobId, default);
        Actor(_customer);
        await JobService().ConfirmAsync(pending.JobId, default);
        var completed = pending;
        Assert.Equal(400, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.SubmitAsync(completed.JobId, new(0, null), default))).Status);
        Actor(_otherCustomer);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.SubmitAsync(completed.JobId, new(5, null), default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.JobReviewsAsync(completed.JobId, default))).Status);
        Actor(_providerUser);
        Assert.Empty(await service.JobReviewsAsync(completed.JobId, default));
    }

    [Fact]
    public async Task ModerationHidesAndRestoresPublicSummaryWithHistory()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = RatingService();
        Actor(_customer);
        var customer = await service.SubmitAsync(job.JobId, new(5, "Please review"), default);
        Actor(_providerUser);
        await service.SubmitAsync(job.JobId, new(4, null), default);
        await service.ReportAsync(job.JobId, customer.RatingId, new("Inappropriate content"), default);
        var admin = Guid.NewGuid();
        var role = Guid.NewGuid();
        _db.Users.Add(new User { UserId = admin, LoginIdentifier = $"{admin}@example.test",
            NormalizedLoginIdentifier = $"{admin}@example.test", AccountStatus = "active" });
        _db.Roles.Add(new Role { RoleId = role, RoleCode = "admin", Scope = "shared" });
        _db.UserRoles.Add(new UserRole { UserId = admin, RoleId = role });
        await _db.SaveChangesAsync();
        Actor(admin);
        Assert.Single((await service.AdminListAsync(1, 20, RatingModerationStatuses.Reported, default)).Items);
        await service.ModerateAsync(customer.RatingId, new(true, "Contains personal information"), default);
        Assert.Null((await service.ProviderSummaryAsync(_provider, default)).AverageRating);
        Assert.Empty((await service.ProviderReviewsAsync(_provider, 1, 20, default)).Items);
        var restored = await service.ModerateAsync(customer.RatingId, new(false, "Content corrected by review"), default);
        Assert.Equal(3, restored.History.Length);
        Assert.Equal(5m, (await service.ProviderSummaryAsync(_provider, default)).AverageRating);
        Actor(_customer);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.ModerateAsync(customer.RatingId, new(true, "No authority"), default))).Status);
    }

    [Theory]
    [InlineData(JobStatuses.Cancelled)]
    [InlineData(JobStatuses.Terminated)]
    public async Task CancelledAndTerminatedJobsCannotBeRated(string status)
    {
        var job = await AcceptedJobAsync();
        job.Status = status;
        if (status == JobStatuses.Cancelled) job.CancelledAtUtc = DateTime.UtcNow;
        else
        {
            job.StartedAtUtc = DateTime.UtcNow;
            job.TerminatedAtUtc = job.StartedAtUtc.Value.AddSeconds(1);
            job.TerminatedByUserId = _providerUser;
        }
        await _db.SaveChangesAsync();
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            RatingService().SubmitAsync(job.JobId, new(5, null), default))).Status);
        Assert.Empty(await _db.JobRatings.ToArrayAsync());
    }

    [Fact]
    public async Task SelfRatingIsRejectedEvenWhenAccountHasBothRoles()
    {
        var job = await PaidReadyJobAsync(5000m);
        var providerRole = await _db.Roles.SingleAsync(x => x.RoleCode == "service_provider");
        _db.UserRoles.Add(new UserRole { UserId = _customer, RoleId = providerRole.RoleId });
        var provider = await _db.Providers.SingleAsync(x => x.ProviderId == _provider);
        provider.UserId = _customer;
        await _db.SaveChangesAsync();
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            RatingService().SubmitAsync(job.JobId, new(5, null), default))).Status);
    }

    [Fact]
    public async Task ConcurrentSameDirectionSubmissionsCreateOneRating()
    {
        var job = await PaidReadyJobAsync(5000m);
        using var source = new SqliteConnection($"Data Source=rating_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        source.Open();
        SqliteTestCompatibility.Register(source);
        _connection.BackupDatabase(source);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<bool> AttemptAsync()
        {
            using var connection = new SqliteConnection(source.ConnectionString);
            await connection.OpenAsync();
            SqliteTestCompatibility.Register(connection);
            await using var attemptDb = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
                .UseSqlite(connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _customer.ToString())], "test"))
            } };
            var service = new JobRatingService(attemptDb, http, TimeProvider.System,
                new NotificationService(attemptDb, TimeProvider.System, http));
            await gate.Task;
            try { await service.SubmitAsync(job.JobId, new(5, null), default); return true; }
            catch (Exception error) when (error is JobProblem or DbUpdateException or SqliteException)
            { return false; }
        }

        var first = AttemptAsync();
        var second = AttemptAsync();
        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, x => x);
        await using var check = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(source).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        Assert.Single(await check.JobRatings.Where(x => x.JobId == job.JobId).ToArrayAsync());
    }
}

internal sealed class ShiftedRatingClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
