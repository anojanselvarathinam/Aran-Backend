using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private PaymentService CreatePaymentService() => new(_db, _http, TimeProvider.System,
        new AuditLogService(_db, TimeProvider.System),
        new NotificationService(_db, TimeProvider.System, _http), new FinanceTestEnvironment());

    private async Task<Job> PaidReadyJobAsync(decimal labour)
    {
        var current = await _db.Services.SingleAsync(x => x.ServiceId == _service);
        var version = new ServiceLabourChargeVersion { VersionId = Guid.NewGuid(), ServiceId = _service,
            AmountLkr = labour, ChangedByAdminUserId = Guid.NewGuid(), EffectiveAtUtc = DateTime.UtcNow };
        _db.ServiceLabourChargeVersions.Add(version);
        current.FixedLabourChargeLkr = labour;
        current.LabourPriceVersionId = version.VersionId;
        await _db.SaveChangesAsync();
        var job = await AcceptedJobAsync();
        var quotation = await _db.Quotations.SingleAsync(x => x.JobId == job.JobId);
        quotation.LabourTotalLkr = labour;
        quotation.CustomerTotalLkr = labour
            + quotation.MaterialsTotalLkr
            + quotation.InspectionTotalLkr
            + quotation.TravelTotalLkr;
        await _db.SaveChangesAsync();
        Actor(_providerUser);
        var start = await JobService().StartAsync(job.JobId, default);
        Actor(_customer);
        await JobService().DecideStartAsync(job.JobId, start.ActiveStartRequestId!.Value, true, null, default);
        Actor(_providerUser);
        await JobService().CompleteAsync(job.JobId, default);
        Actor(_customer);
        await JobService().ConfirmAsync(job.JobId, default);
        if (!await _db.CommissionRateVersions.AnyAsync())
            _db.CommissionRateVersions.Add(new() { VersionId = PaymentService.InitialVersionId,
                FirstRatePercent = 10m, SecondRatePercent = 15m, RemainingRatePercent = 20m,
                EffectiveAtUtc = DateTime.UnixEpoch });
        await _db.SaveChangesAsync();
        return job;
    }

    [Fact]
    public async Task CardSimulationRejectsRawCardDataAndRequiresSyntheticIdentifier()
    {
        var job = await PaidReadyJobAsync(5000m);
        Actor(_customer);
        var service = CreatePaymentService();
        var error = await Assert.ThrowsAsync<JobProblem>(() => service.CardAsync(job.JobId,
            "4111111111111111", "Paid", default));
        Assert.Equal(400, error.Status);
        Assert.Contains("synthetic", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.JobPayments.ToListAsync());
        var pending = await service.CardAsync(job.JobId,
            PaymentService.SyntheticDevelopmentTestCardToken, "Pending", default);
        Assert.Equal("Pending", pending.Status);
        Assert.DoesNotContain("4111111111111111", System.Text.Json.JsonSerializer.Serialize(pending));
    }

    [Fact]
    public void CardRequestRejectsRawCredentialFieldsWithoutEchoingThem()
    {
        var json = "{\"testCardToken\":\"NEARFIX_TEST_CARD_V1\",\"outcome\":\"Paid\",\"cardNumber\":\"4111111111111111\",\"cvv\":\"123\"}";
        var error = Assert.Throws<System.Text.Json.JsonException>(() =>
            System.Text.Json.JsonSerializer.Deserialize<SimulatedCardRequest>(json));
        Assert.DoesNotContain("4111111111111111", error.Message);
        Assert.DoesNotContain("123", error.Message);
    }

    [Fact]
    public async Task CommissionIsChargedOnQuotedLabourOnlyNotMaterials()
    {
        var job = await PaidReadyJobAsync(5000m);
        var quotation = await _db.Quotations.SingleAsync(x => x.JobId == job.JobId);
        quotation.MaterialsTotalLkr = 2500m;
        quotation.CustomerTotalLkr = 7500m;
        await _db.SaveChangesAsync();
        var service = CreatePaymentService();
        Actor(_customer);
        var pending = await service.CashAsync(job.JobId, default);
        Assert.Equal(7500m, pending.TotalLkr);
        Actor(_providerUser);
        var paid = await service.ConfirmCashAsync(job.JobId, default);
        Assert.Equal(7500m, paid.TotalLkr);
        Assert.Equal(500m, paid.CommissionLkr);
    }

    [Fact]
    public async Task CashRequiresProviderConfirmationAndCreatesOutstandingCommission()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = CreatePaymentService();
        Actor(_customer);
        var pending = await service.CashAsync(job.JobId, default);
        Assert.Equal("AwaitingCashConfirmation", pending.Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.CashAsync(job.JobId, default))).Status);
        Actor(_providerUser);
        var paid = await service.ConfirmCashAsync(job.JobId, default);
        Assert.Equal(500m, paid.CommissionLkr);
        Assert.Equal(500m, (await service.EarningsAsync(default)).OutstandingCommissionLkr);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmCashAsync(job.JobId, default))).Status);
        Assert.Single(await _db.JobPayments.ToArrayAsync());
    }

    [Fact]
    public async Task FailedSimulatedCardCreatesNoEarningsOrCommission()
    {
        var job = await PaidReadyJobAsync(8000m);
        var service = CreatePaymentService();
        Actor(_customer);
        var failed = await service.CardAsync(job.JobId, "Failed", default);
        Assert.Equal("Failed", failed.Status);
        Actor(_providerUser);
        var totals = await service.EarningsAsync(default);
        Assert.Equal(0m, totals.NetEarningsLkr);
        Assert.Empty(await service.CommissionHistoryAsync(default));
    }

    [Fact]
    public async Task FailedCardCanBeRetriedAndPreservesAttemptHistory()
    {
        var job = await PaidReadyJobAsync(8000m);
        var service = CreatePaymentService();
        Actor(_customer);
        var failed = await service.CardAsync(job.JobId, "Failed", default);
        var paid = await service.CardAsync(job.JobId, "Paid", default);
        Assert.NotEqual(failed.PaymentId, paid.PaymentId);
        Assert.Equal("Paid", (await service.ReadAsync(job.JobId, default)).Status);
        var attempts = await service.CustomerHistoryAsync(job.JobId, default);
        Assert.Equal(2, attempts.Length);
        Assert.Single(attempts, x => x.Status == "Failed");
        Assert.Single(attempts, x => x.Status == "Paid");
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.CardAsync(job.JobId, "Paid", default))).Status);
        Actor(_providerUser);
        var earnings = await service.EarningsAsync(default);
        Assert.Equal(8000m, earnings.SimulatedPaidJobValueLkr);
        Assert.Equal(800m, earnings.SimulatedCommissionCalculatedLkr);
        Assert.Single(await service.CommissionHistoryAsync(default));
    }

    [Fact]
    public async Task FailedCardCanSwitchToCashWithoutChargingTwice()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = CreatePaymentService();
        Actor(_customer);
        await service.CardAsync(job.JobId, "Failed", default);
        var cash = await service.CashAsync(job.JobId, default);
        Assert.Equal("AwaitingCashConfirmation", cash.Status);
        Actor(_providerUser);
        await service.ConfirmCashAsync(job.JobId, default);
        Assert.Equal(500m, (await service.EarningsAsync(default)).OutstandingCommissionLkr);
        Assert.Equal(2, (await service.ProviderHistoryAsync(default)).Length);
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.CardAsync(job.JobId, "Paid", default))).Status);
    }

    [Fact]
    public async Task PendingCardMustResolveBeforeAnotherAttempt()
    {
        var job = await PaidReadyJobAsync(5000m);
        var service = CreatePaymentService();
        Actor(_customer);
        var pending = await service.CardAsync(job.JobId, "Pending", default);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.CashAsync(job.JobId, default))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.CardAsync(job.JobId, "Paid", default))).Status);
        var failed = await service.ResolveCardAsync(job.JobId, pending.PaymentId!.Value, "Failed", default);
        Assert.Equal("Failed", failed.Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.ResolveCardAsync(job.JobId, pending.PaymentId.Value, "Paid", default))).Status);
        await service.CashAsync(job.JobId, default);
        Assert.Equal(2, (await service.CustomerHistoryAsync(job.JobId, default)).Length);
    }

    [Fact]
    public async Task PendingCardCanSucceedOnceWithOriginalRateVersion()
    {
        var job = await PaidReadyJobAsync(10001m);
        var service = CreatePaymentService();
        Actor(_customer);
        var pending = await service.CardAsync(job.JobId, "Pending", default);
        var paid = await service.ResolveCardAsync(job.JobId, pending.PaymentId!.Value, "Paid", default);
        Assert.Equal(pending.CommissionVersionId, paid.CommissionVersionId);
        Assert.Equal(1000.15m, paid.CommissionLkr);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.ResolveCardAsync(job.JobId, pending.PaymentId.Value, "Paid", default))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() =>
            service.CashAsync(job.JobId, default))).Status);
        Actor(_providerUser);
        Assert.Single(await service.CommissionHistoryAsync(default));
    }

    [Fact]
    public async Task ConcurrentCardAttemptsLeaveAtMostOnePaidRecord()
    {
        var job = await PaidReadyJobAsync(8000m);
        var source = new SqliteConnection($"Data Source=retry_{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        source.Open();
        using (source)
        {
            SqliteTestCompatibility.Register(source);
            _connection.BackupDatabase(source);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<bool> AttemptAsync()
            {
                using var connection = new SqliteConnection(source.ConnectionString);
                await connection.OpenAsync();
                SqliteTestCompatibility.Register(connection);
                await using var attemptDb = new Aran.Api.Infrastructure.Persistence.AranDbContext(
                    new DbContextOptionsBuilder<Aran.Api.Infrastructure.Persistence.AranDbContext>()
                        .UseSqlite(connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
                var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim("sub", _customer.ToString())], "test"))
                } };
                var service = new PaymentService(attemptDb, http, TimeProvider.System,
                    new AuditLogService(attemptDb, TimeProvider.System),
                    new NotificationService(attemptDb, TimeProvider.System, http),
                    new FinanceTestEnvironment());
                await gate.Task;
                try { await service.CardAsync(job.JobId, "Paid", default); return true; }
                catch (Exception error) when (error is JobProblem or DbUpdateException or SqliteException)
                { return false; }
            }

            var first = AttemptAsync();
            var second = AttemptAsync();
            gate.SetResult();
            var results = await Task.WhenAll(first, second);
            Assert.Single(results, x => x);
            await using var check = new Aran.Api.Infrastructure.Persistence.AranDbContext(
                new DbContextOptionsBuilder<Aran.Api.Infrastructure.Persistence.AranDbContext>()
                    .UseSqlite(source).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            Assert.Equal(1, await check.JobPayments.CountAsync(x => x.JobId == job.JobId && x.Status == "Paid"));
            Assert.Equal(800m, (await check.JobPayments.SingleAsync(x => x.JobId == job.JobId)).CommissionLkr);
        }
    }

    [Fact]
    public async Task CardDeductsOldestCashDebtAndKeepsNetNonNegative()
    {
        var cashJob = await PaidReadyJobAsync(5000m);
        var service = CreatePaymentService();
        Actor(_customer);
        await service.CashAsync(cashJob.JobId, default);
        Actor(_providerUser);
        await service.ConfirmCashAsync(cashJob.JobId, default);
        var cardJob = await PaidReadyJobAsync(8000m);
        Actor(_customer);
        var card = await service.CardAsync(cardJob.JobId, "Paid", default);
        Assert.True(card.IsSimulated);
        Assert.Equal(800m, card.CommissionLkr);
        Assert.Equal(500m, card.PreviousCommissionDeductedLkr);
        Assert.Equal(6700m, card.NetCardEarningsLkr);
        Actor(_providerUser);
        var earnings = await service.EarningsAsync(default);
        Assert.Equal(500m, earnings.OutstandingCommissionLkr);
        Assert.Equal(0m, earnings.SimulatedRemainingOutstandingCommissionLkr);
        Assert.Equal(1300m, earnings.SimulatedCommissionDeductionsLkr);
        Assert.Equal(6700m, earnings.SimulatedNetCardEarningsLkr);
        Assert.Equal(5000m, earnings.NetEarningsLkr);
        Assert.Equal(5000m, earnings.TotalPaidJobValueLkr);
        Assert.Equal(8000m, earnings.SimulatedPaidJobValueLkr);
        Assert.Equal(500m, earnings.TotalCommissionLkr);
        Assert.Equal(800m, earnings.SimulatedCommissionCalculatedLkr);
        Assert.True(Assert.Single(await service.AllocationsAsync(default)).IsSimulated);
        var cashCommission = (await service.CommissionHistoryAsync(default))
            .Single(x => x.JobId == cashJob.JobId);
        Assert.Equal(500m, cashCommission.OutstandingLkr);
        Assert.Equal(0m, cashCommission.DeductedLkr);
        Assert.Equal(500m, cashCommission.SimulatedDeductedLkr);
        var cardCommission = (await service.CommissionHistoryAsync(default))
            .Single(x => x.JobId == cardJob.JobId);
        Assert.Equal(0m, cardCommission.CommissionDueLkr);
        Assert.Equal(800m, cardCommission.SimulatedCommissionCalculatedLkr);
    }

    [Fact]
    public async Task PartialCardDeductionCarriesCashDebtForward()
    {
        var cashJob = await PaidReadyJobAsync(50000m);
        var service = CreatePaymentService();
        Actor(_customer);
        await service.CashAsync(cashJob.JobId, default);
        Actor(_providerUser);
        await service.ConfirmCashAsync(cashJob.JobId, default);
        var cardJob = await PaidReadyJobAsync(1000m);
        Actor(_customer);
        var card = await service.CardAsync(cardJob.JobId, "Paid", default);
        Assert.Equal(100m, card.CommissionLkr);
        Assert.Equal(900m, card.PreviousCommissionDeductedLkr);
        Assert.Equal(0m, card.NetCardEarningsLkr);
        Actor(_providerUser);
        var earnings = await service.EarningsAsync(default);
        Assert.Equal(7000m, earnings.OutstandingCommissionLkr);
        Assert.Equal(6100m, earnings.SimulatedRemainingOutstandingCommissionLkr);
    }

    [Fact]
    public async Task LaterSimulatedCardDoesNotAllocateTheSameCashDebtAgain()
    {
        var cashJob = await PaidReadyJobAsync(5000m);
        var service = CreatePaymentService();
        Actor(_customer);
        await service.CashAsync(cashJob.JobId, default);
        Actor(_providerUser);
        await service.ConfirmCashAsync(cashJob.JobId, default);
        var firstCardJob = await PaidReadyJobAsync(8000m);
        Actor(_customer);
        await service.CardAsync(firstCardJob.JobId, "Paid", default);
        var secondCardJob = await PaidReadyJobAsync(2000m);
        Actor(_customer);
        var secondCard = await service.CardAsync(secondCardJob.JobId, "Paid", default);
        Assert.Equal(0m, secondCard.PreviousCommissionDeductedLkr);
        Assert.Equal(1800m, secondCard.NetCardEarningsLkr);
        Actor(_providerUser);
        Assert.Single(await service.AllocationsAsync(default));
        Assert.Equal(500m, (await service.EarningsAsync(default)).OutstandingCommissionLkr);
    }

    [Fact]
    public async Task UnapprovedLabourAndWrongActorsCannotCreatePayment()
    {
        var job = await AcceptedJobAsync();
        var service = CreatePaymentService();
        Actor(_customer);
        Assert.Equal(409, (await Assert.ThrowsAsync<JobProblem>(() => service.CashAsync(job.JobId, default))).Status);
        Actor(_providerUser);
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.CashAsync(job.JobId, default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<JobProblem>(() => service.ConfirmCashAsync(job.JobId, default))).Status);
    }
}

internal sealed class FinanceTestEnvironment : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "Aran.UnitTests";
    public string WebRootPath { get; set; } = string.Empty;
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; } = string.Empty;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

