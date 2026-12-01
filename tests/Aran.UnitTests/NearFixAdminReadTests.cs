using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingTests
{
    private async Task<Guid> AdminActorAsync()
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
    public async Task AdminDirectoryAndSummaryAreScopedAndRevokedRoleIsRejected()
    {
        Actor(_customer);
        var booking = await _bookings.CreateAsync(Request(), default);
        var admin = await AdminActorAsync();
        Actor(admin);
        var service = new AdminNearFixReadService(_db, _http);
        var customers = await service.CustomersAsync(new AdminQuery(), default);
        Assert.Single(customers.Items);
        Assert.Equal(_customer, customers.Items[0].UserId);
        Assert.Equal(1, customers.TotalCount);
        Assert.Single((await service.ProvidersAsync(new AdminQuery(Type: "Verified"), default)).Items);
        Assert.Contains((await service.ProviderDetailAsync(_provider, default)).Services,
            x => x.ServiceId == _service);
        Assert.Single((await service.BookingsAsync(new AdminQuery(Status: "Pending"), default)).Items);
        Assert.Single((await service.BookingHistoryAsync(booking.BookingId, default)));
        var summary = await service.SummaryAsync(default);
        Assert.Equal(1, summary.TotalCustomers);
        Assert.Equal(1, summary.BookingsByStatus["Pending"]);
        Assert.Equal(0m, summary.Finance.RealCommissionCollectedLkr);
        var monthly = await service.MonthlyAsync("bookings", DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddDays(1), default);
        Assert.Single(monthly);
        Assert.Equal(1, monthly[0].Count);
        var report = await service.BookingReportAsync(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)), default);
        Assert.Single(report.Series["createdAtUtc"]);
        _db.UserRoles.Remove(await _db.UserRoles.SingleAsync(x => x.UserId == admin));
        await _db.SaveChangesAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<JobProblem>(() => service.SummaryAsync(default))).Status);
    }

    [Fact]
    public async Task PaymentPagesIncludeAttemptsBeyondOneHundredAndSeparateFinance()
    {
        var job = await AcceptedJobAsync();
        var admin = await AdminActorAsync();
        Actor(admin);
        var service = new AdminNearFixReadService(_db, _http);
        var rate = Guid.NewGuid();
        _db.CommissionRateVersions.Add(new CommissionRateVersion { VersionId = rate,
            FirstRatePercent = 10m, SecondRatePercent = 15m, RemainingRatePercent = 20m,
            EffectiveAtUtc = DateTime.UtcNow });
        for (var i = 0; i < 105; i++)
            _db.JobPayments.Add(new JobPayment { PaymentId = Guid.NewGuid(), JobId = job.JobId,
                ProviderId = _provider, CustomerUserId = _customer, CommissionVersionId = rate,
                Method = "Card", Status = "Failed", LabourLkr = 100m, TotalLkr = 100m,
                IsSimulated = true, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-i) });
        await _db.SaveChangesAsync();
        var first = await service.PaymentsAsync(new AdminQuery(PageSize: 100), default);
        var second = await service.PaymentsAsync(new AdminQuery(Page: 2, PageSize: 100), default);
        Assert.Equal(105, first.TotalCount);
        Assert.Equal(100, first.Items.Length);
        Assert.Equal(5, second.Items.Length);
        Assert.Equal(105, (await service.SummaryAsync(default)).FailedPaymentAttempts);
        Assert.Equal(0m, (await service.FinanceAsync(default)).RealCommissionCalculatedLkr);
    }

    [Fact]
    public async Task AdminFinanceKeepsSimulatedDeductionSeparateFromRealCommission()
    {
        var cashJob = await PaidReadyJobAsync(5000m);
        var payment = CreatePaymentService();
        Actor(_customer);
        await payment.CashAsync(cashJob.JobId, default);
        Actor(_providerUser);
        await payment.ConfirmCashAsync(cashJob.JobId, default);
        var cardJob = await PaidReadyJobAsync(8000m);
        Actor(_customer);
        await payment.CardAsync(cardJob.JobId, "Paid", default);
        var admin = await AdminActorAsync();
        Actor(admin);
        var service = new AdminNearFixReadService(_db, _http);
        var finance = await service.FinanceAsync(default);
        Assert.Equal(500m, finance.RealCommissionCalculatedLkr);
        Assert.Equal(0m, finance.RealCommissionCollectedLkr);
        Assert.Equal(500m, finance.RealOutstandingCommissionLkr);
        Assert.Equal(8000m, finance.SimulatedCardPaymentsLkr);
        Assert.Equal(1300m, finance.SimulatedCommissionDeductionsLkr);
        Assert.Equal(6700m, finance.SimulatedProviderEarningsLkr);
        var commissions = await service.CommissionsAsync(new AdminQuery(), default);
        Assert.Equal(2, commissions.TotalCount);
        Assert.Equal(500m, commissions.Items.Single(x => x.JobId == cashJob.JobId).RealOutstandingLkr);
    }
}
