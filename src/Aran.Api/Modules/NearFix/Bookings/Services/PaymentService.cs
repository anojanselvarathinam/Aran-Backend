using System.Data;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed record CommissionRates(decimal FirstRatePercent, decimal SecondRatePercent, decimal RemainingRatePercent,
    Guid VersionId, DateTime EffectiveAtUtc);
public sealed record CommissionRateUpdate(decimal FirstRatePercent, decimal SecondRatePercent, decimal RemainingRatePercent);
public sealed record PaymentView(Guid JobId, string? Method, string? Status, bool IsSimulated,
    decimal? LabourLkr, decimal TransportLkr, decimal? TotalLkr, decimal? CommissionLkr,
    decimal PreviousCommissionDeductedLkr, decimal NetCardEarningsLkr, Guid? CommissionVersionId,
    DateTime? PaidAtUtc, string? Blocker, Guid? PaymentId);
public sealed record EarningsView(decimal TotalPaidJobValueLkr, decimal TotalCashReceivedLkr,
    decimal TotalCardPaymentsLkr, decimal TotalLabourEarningsLkr, decimal TransportEarningsLkr,
    decimal TotalCommissionLkr, decimal OutstandingCommissionLkr, decimal CommissionDeductionsLkr,
    decimal NetEarningsLkr, decimal SimulatedRemainingOutstandingCommissionLkr,
    decimal SimulatedCommissionDeductionsLkr, decimal SimulatedNetCardEarningsLkr,
    decimal SimulatedPaidJobValueLkr, decimal SimulatedCardPaymentsLkr,
    decimal SimulatedLabourEarningsLkr, decimal SimulatedCommissionCalculatedLkr);
public sealed record CommissionHistoryItem(Guid JobId, Guid PaymentId, decimal CommissionDueLkr,
    decimal DeductedLkr, decimal OutstandingLkr, Guid RateVersionId, bool IsSimulated, DateTime PaidAtUtc,
    decimal SimulatedDeductedLkr, decimal SimulatedRemainingOutstandingLkr,
    decimal SimulatedCommissionCalculatedLkr);
public sealed record AllocationView(Guid DebtPaymentId, Guid CardPaymentId, decimal AmountLkr,
    DateTime CreatedAtUtc, bool IsSimulated);

public sealed class PaymentService(AranDbContext db, IHttpContextAccessor context, TimeProvider clock,
    AuditLogService audit, NotificationService notifications, IWebHostEnvironment environment)
{
    public const string SyntheticDevelopmentTestCardToken = "NEARFIX_TEST_CARD_V1";
    public static readonly Guid InitialVersionId = Guid.Parse("e9f16c7e-d781-459b-963a-0aa9287b32ce");

    public static decimal CalculateCommission(decimal labour, CommissionRates rates)
    {
        if (labour < 0) throw new ArgumentOutOfRangeException(nameof(labour));
        return decimal.Round(Math.Min(labour, 10000m) * rates.FirstRatePercent / 100m
            + Math.Min(Math.Max(labour - 10000m, 0m), 40000m) * rates.SecondRatePercent / 100m
            + Math.Max(labour - 50000m, 0m) * rates.RemainingRatePercent / 100m,
            2, MidpointRounding.AwayFromZero);
    }

    private async Task<Guid> ActorAsync(string role, string scope, CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == role && x.Role.Scope == scope, ct))
            throw new JobProblem(403, "Financial access denied.");
        return id;
    }

    private async Task<Guid> ProviderAsync(CancellationToken ct)
    {
        var actor = await ActorAsync("service_provider", "nearfix", ct);
        return await db.Providers.Where(x => x.UserId == actor).Select(x => x.ProviderId)
            .SingleOrDefaultAsync(ct) is var id && id != Guid.Empty
            ? id : throw new JobProblem(403, "Financial access denied.");
    }

    private async Task<Job> CustomerJobAsync(Guid id, CancellationToken ct)
    {
        var actor = await ActorAsync("normal_user", "shared", ct);
        return await db.Jobs.Include(x => x.Booking).SingleOrDefaultAsync(x => x.JobId == id
            && x.Booking.CustomerUserId == actor, ct) ?? throw new JobProblem(404, "Job not found.");
    }

    private static PaymentView View(Job job, JobFinancialAmount? amount, JobPayment? payment,
        Quotation? quotation = null)
        => new(job.JobId, payment?.Method, payment?.Status, payment?.IsSimulated ?? false,
            payment?.LabourLkr ?? Amounts(job, amount, quotation)?.Labour,
            payment?.TransportLkr ?? Amounts(job, amount, quotation)?.Transport ?? 0m,
            payment?.TotalLkr ?? Amounts(job, amount, quotation)?.Total,
            payment?.Status == "Paid" ? payment.CommissionLkr : null,
            payment?.PreviousCommissionDeductedLkr ?? 0m, payment?.NetCardEarningsLkr ?? 0m,
            payment?.CommissionVersionId, payment?.PaidAtUtc,
            job.Status != JobStatuses.Completed ? "Job is not completed."
            : Amounts(job, amount, quotation) is null ? "An approved price is required."
            : null, payment?.PaymentId);

    public async Task<PaymentView> ReadAsync(Guid id, CancellationToken ct)
    {
        var job = await CustomerJobAsync(id, ct);
        var amount = await db.JobFinancialAmounts.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id, ct);
        var quotation = await db.Quotations.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id
            && x.Status == QuotationStatuses.Approved, ct);
        var payment = await db.JobPayments.AsNoTracking().Where(x => x.JobId == id)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.PaymentId)
            .FirstOrDefaultAsync(ct);
        return View(job, amount, payment, quotation);
    }

    public async Task<JobPayment[]> CustomerHistoryAsync(Guid id, CancellationToken ct)
    {
        _ = await CustomerJobAsync(id, ct);
        return await db.JobPayments.AsNoTracking().Where(x => x.JobId == id)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.PaymentId).ToArrayAsync(ct);
    }

    private async Task<(JobFinancialAmount Amount, CommissionRateVersion Rate, Quotation? Quotation)> ReadyAsync(Job job, CancellationToken ct)
    {
        if (job.Status != JobStatuses.Completed) throw new JobProblem(409, "Only completed jobs can be paid.");
        if (await db.JobPayments.AnyAsync(x => x.JobId == job.JobId && x.Status != "Failed", ct))
            throw new JobProblem(409, "Job already has an unresolved or paid payment.");
        var quotation = await db.Quotations.SingleOrDefaultAsync(x => x.JobId == job.JobId
            && x.Status == QuotationStatuses.Approved, ct);
        // Fixed-price jobs (no quotation) are paid at the labour price agreed when booking.
        var amount = quotation is null
            ? await db.JobFinancialAmounts.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == job.JobId, ct)
            : new JobFinancialAmount
            {
                JobId = job.JobId,
                LabourLkr = quotation.LabourTotalLkr,
                ApprovedByUserId = quotation.DecidedByUserId ?? Guid.Empty,
                ApprovedAtUtc = quotation.DecidedAtUtc ?? clock.GetUtcNow().UtcDateTime,
                LabourPriceVersionId = job.Booking.LabourPriceVersionId
            };
        if (amount is null || Amounts(job, amount, quotation) is not { Labour: > 0 })
            throw new JobProblem(409, "An approved price is required before payment.");
        var rate = await db.CommissionRateVersions.OrderByDescending(x => x.EffectiveAtUtc)
            .ThenByDescending(x => x.VersionId).FirstAsync(ct);
        return (amount, rate, quotation);
    }

    public async Task<PaymentView> CashAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await CustomerJobAsync(id, ct);
        var (amount, rate, quotation) = await ReadyAsync(job, ct);
        var payment = NewPayment(job, amount, quotation, rate, "Cash", "AwaitingCashConfirmation", false);
        await OrderAttemptAsync(payment, ct);
        db.JobPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(job, amount, payment, quotation);
    }

    public async Task<PaymentView> ConfirmCashAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await ProviderAsync(ct);
        var payment = await db.JobPayments.Include(x => x.Job).ThenInclude(x => x.Booking)
            .SingleOrDefaultAsync(x => x.JobId == id && x.ProviderId == provider
                && x.Method == "Cash" && x.Status != "Failed", ct)
            ?? throw new JobProblem(404, "Payment not found.");
        if (payment.Method != "Cash" || payment.Status != "AwaitingCashConfirmation"
            || payment.Job.Status != JobStatuses.Completed)
            throw new JobProblem(409, "Cash payment cannot be confirmed.");
        var actor = await ActorAsync("service_provider", "nearfix", ct);
        var rate = await db.CommissionRateVersions.SingleAsync(x => x.VersionId == payment.CommissionVersionId, ct);
        payment.CommissionLkr = CalculateCommission(await CommissionBaseAsync(payment, ct), ToRates(rate));
        payment.Status = "Paid";
        payment.PaidAtUtc = clock.GetUtcNow().UtcDateTime;
        payment.ConfirmedByUserId = actor;
        notifications.Stage(new(payment.CustomerUserId, NotificationType.NearFixPaymentRecorded, id), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var quotation = await db.Quotations.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id
            && x.Status == QuotationStatuses.Approved, ct);
        var amount = await db.JobFinancialAmounts.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id, ct);
        return View(payment.Job, amount, payment, quotation);
    }

    public async Task<PaymentView> CardAsync(Guid id, string syntheticTestCardToken, string outcome, CancellationToken ct)
    {
        RequireSimulation();
        if (syntheticTestCardToken != SyntheticDevelopmentTestCardToken)
            throw new JobProblem(400, "Use the supported synthetic test-card token; card credentials are not accepted.");
        if (outcome is not ("Pending" or "Failed" or "Paid"))
            throw new JobProblem(400, "Invalid simulated outcome.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await CustomerJobAsync(id, ct);
        var (amount, rate, quotation) = await ReadyAsync(job, ct);
        var payment = NewPayment(job, amount, quotation, rate, "Card", outcome, true);
        await OrderAttemptAsync(payment, ct);
        if (outcome == "Paid") await CompleteSimulatedCardAsync(payment, ct);
        db.JobPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(job, amount, payment, quotation);
    }

    public Task<PaymentView> CardAsync(Guid id, string outcome, CancellationToken ct)
        => CardAsync(id, SyntheticDevelopmentTestCardToken, outcome, ct);

    public async Task<PaymentView> ResolveCardAsync(Guid id, Guid attemptId, string outcome, CancellationToken ct)
    {
        RequireSimulation();
        if (outcome is not ("Failed" or "Paid"))
            throw new JobProblem(400, "Invalid simulated outcome.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var job = await CustomerJobAsync(id, ct);
        var payment = await db.JobPayments.SingleOrDefaultAsync(x => x.PaymentId == attemptId
            && x.JobId == id && x.CustomerUserId == job.Booking.CustomerUserId, ct)
            ?? throw new JobProblem(404, "Payment attempt not found.");
        if (job.Status != JobStatuses.Completed || payment.Method != "Card"
            || !payment.IsSimulated || payment.Status != "Pending")
            throw new JobProblem(409, "Card attempt is not pending.");
        payment.Status = outcome;
        if (outcome == "Paid") await CompleteSimulatedCardAsync(payment, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var quotation = await db.Quotations.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id
            && x.Status == QuotationStatuses.Approved, ct);
        var amount = await db.JobFinancialAmounts.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == id, ct);
        return View(job, amount, payment, quotation);
    }

    /// <summary>
    /// Commission is charged on labour only. The payment row's LabourLkr is the whole service amount
    /// (labour + materials + inspection, so total = service + transport holds), so a quoted job
    /// takes its labour from the approved quotation's labour lines.
    /// </summary>
    private async Task<decimal> CommissionBaseAsync(JobPayment payment, CancellationToken ct)
    {
        var quotedLabour = await db.Quotations.AsNoTracking()
            .Where(x => x.JobId == payment.JobId && x.Status == QuotationStatuses.Approved)
            .Select(x => (decimal?)x.LabourTotalLkr).SingleOrDefaultAsync(ct);
        return quotedLabour ?? payment.LabourLkr;
    }

    private void RequireSimulation()
    {
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            throw new JobProblem(403, "Simulated payments are available only in development and test.");
    }

    private async Task OrderAttemptAsync(JobPayment payment, CancellationToken ct)
    {
        var latest = await db.JobPayments.Where(x => x.JobId == payment.JobId)
            .OrderByDescending(x => x.CreatedAtUtc).Select(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (payment.CreatedAtUtc <= latest) payment.CreatedAtUtc = latest.AddTicks(10);
    }

    private async Task CompleteSimulatedCardAsync(JobPayment payment, CancellationToken ct)
    {
            var rate = await db.CommissionRateVersions.SingleAsync(x => x.VersionId == payment.CommissionVersionId, ct);
            payment.CommissionLkr = CalculateCommission(await CommissionBaseAsync(payment, ct), ToRates(rate));
            payment.PaidAtUtc = clock.GetUtcNow().UtcDateTime;
            var available = payment.TotalLkr - payment.CommissionLkr;
            var debts = await db.JobPayments.AsNoTracking().Where(x => x.ProviderId == payment.ProviderId
                && x.Method == "Cash" && x.Status == "Paid").OrderBy(x => x.PaidAtUtc)
                .ThenBy(x => x.PaymentId).ToArrayAsync(ct);
            var allocations = await db.CommissionAllocations.AsNoTracking()
                .Join(db.JobPayments.AsNoTracking(), allocation => allocation.CardPaymentId,
                    card => card.PaymentId, (allocation, card) => new { allocation, card })
                .Where(x => x.allocation.ProviderId == payment.ProviderId && x.card.IsSimulated)
                .GroupBy(x => x.allocation.DebtPaymentId)
                .Select(x => new { PaymentId = x.Key, Amount = x.Sum(a => a.allocation.AmountLkr) })
                .ToDictionaryAsync(x => x.PaymentId, x => x.Amount, ct);
            foreach (var debt in debts)
            {
                var due = debt.CommissionLkr - allocations.GetValueOrDefault(debt.PaymentId);
                var deduction = Math.Min(Math.Max(due, 0m), available);
                if (deduction <= 0) continue;
                db.CommissionAllocations.Add(new() { AllocationId = Guid.NewGuid(),
                    DebtPaymentId = debt.PaymentId, CardPaymentId = payment.PaymentId,
                    ProviderId = payment.ProviderId, AmountLkr = deduction,
                    CreatedAtUtc = payment.PaidAtUtc.Value });
                available -= deduction;
                payment.PreviousCommissionDeductedLkr += deduction;
            }
            payment.NetCardEarningsLkr = available;
            notifications.Stage(new(payment.CustomerUserId, NotificationType.NearFixPaymentRecorded, payment.JobId), ct);
    }

    private JobPayment NewPayment(Job job, JobFinancialAmount amount, Quotation? quotation,
        CommissionRateVersion rate, string method, string status, bool simulated)
    {
        var (labour, transport, total) = Amounts(job, amount, quotation)!.Value;
        return new() { PaymentId = Guid.NewGuid(), JobId = job.JobId, ProviderId = job.ProviderId,
            CustomerUserId = job.Booking.CustomerUserId, CommissionVersionId = rate.VersionId,
            Method = method, Status = status, IsSimulated = simulated, LabourLkr = labour,
            TransportLkr = transport, TotalLkr = total,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
    }

    /// <summary>
    /// The amount the customer pays. An approved quotation is authoritative: everything except travel
    /// (labour, materials, inspection) is the service amount, so total = service + transport as the
    /// payment table requires. Without a quotation the fixed labour price agreed at booking applies.
    /// </summary>
    private static (decimal Labour, decimal Transport, decimal Total)? Amounts(Job job,
        JobFinancialAmount? amount, Quotation? quotation)
    {
        if (quotation is not null)
            return (quotation.CustomerTotalLkr - quotation.TravelTotalLkr, quotation.TravelTotalLkr, quotation.CustomerTotalLkr);
        if (amount is null) return null;
        var transport = job.Booking?.AgreedTransportChargeLkr ?? 0m;
        return (amount.LabourLkr, transport, amount.LabourLkr + transport);
    }

    private static CommissionRates ToRates(CommissionRateVersion x)
        => new(x.FirstRatePercent, x.SecondRatePercent, x.RemainingRatePercent,
            x.VersionId, x.EffectiveAtUtc);

    public async Task<CommissionRates> RatesAsync(CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        return ToRates(await db.CommissionRateVersions.AsNoTracking()
            .OrderByDescending(x => x.EffectiveAtUtc).ThenByDescending(x => x.VersionId).FirstAsync(ct));
    }

    public async Task<CommissionRates[]> RateHistoryAsync(CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        return await db.CommissionRateVersions.AsNoTracking()
            .OrderByDescending(x => x.EffectiveAtUtc).ThenByDescending(x => x.VersionId)
            .Select(x => new CommissionRates(x.FirstRatePercent, x.SecondRatePercent,
                x.RemainingRatePercent, x.VersionId, x.EffectiveAtUtc)).ToArrayAsync(ct);
    }

    public async Task<CommissionRates> UpdateRatesAsync(CommissionRateUpdate update, CancellationToken ct)
    {
        foreach (var value in new[] { update.FirstRatePercent, update.SecondRatePercent, update.RemainingRatePercent })
            if (value is < 0 or > 100 || decimal.Round(value, 2) != value)
                throw new JobProblem(400, "Invalid commission percentage.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await ActorAsync("admin", "shared", ct);
        var previous = await db.CommissionRateVersions.OrderByDescending(x => x.EffectiveAtUtc)
            .ThenByDescending(x => x.VersionId).FirstAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (now <= previous.EffectiveAtUtc) now = previous.EffectiveAtUtc.AddTicks(10);
        var rate = new CommissionRateVersion { VersionId = Guid.NewGuid(),
            FirstRatePercent = update.FirstRatePercent, SecondRatePercent = update.SecondRatePercent,
            RemainingRatePercent = update.RemainingRatePercent, EffectiveAtUtc = now, UpdatedByUserId = actor };
        db.CommissionRateVersions.Add(rate);
        audit.Stage(new(actor, AuditModule.NearFix, AuditAction.Updated, AuditEntityType.CommissionSetting,
            rate.VersionId, JsonSerializer.SerializeToElement(ToRates(previous)),
            JsonSerializer.SerializeToElement(ToRates(rate))), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToRates(rate);
    }

    public async Task<JobPayment[]> ProviderHistoryAsync(CancellationToken ct)
    {
        var provider = await ProviderAsync(ct);
        return await db.JobPayments.AsNoTracking().Where(x => x.ProviderId == provider)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.PaymentId).ToArrayAsync(ct);
    }

    public async Task<CommissionHistoryItem[]> CommissionHistoryAsync(CancellationToken ct)
    {
        var payments = await ProviderHistoryAsync(ct);
        var provider = await ProviderAsync(ct);
        var sums = await db.CommissionAllocations.AsNoTracking()
            .Join(db.JobPayments.AsNoTracking(), allocation => allocation.CardPaymentId,
                card => card.PaymentId, (allocation, card) => new { allocation, card })
            .Where(x => x.allocation.ProviderId == provider)
            .GroupBy(x => new { x.allocation.DebtPaymentId, x.card.IsSimulated })
            .Select(x => new { x.Key.DebtPaymentId, x.Key.IsSimulated,
                Amount = x.Sum(a => a.allocation.AmountLkr) }).ToArrayAsync(ct);
        var real = sums.Where(x => !x.IsSimulated).ToDictionary(x => x.DebtPaymentId, x => x.Amount);
        var simulated = sums.Where(x => x.IsSimulated).ToDictionary(x => x.DebtPaymentId, x => x.Amount);
        return payments.Where(x => x.Status == "Paid").Select(x => new CommissionHistoryItem(
            x.JobId, x.PaymentId, x.IsSimulated ? 0m : x.CommissionLkr,
            x.Method == "Cash" ? real.GetValueOrDefault(x.PaymentId)
                : x.IsSimulated ? 0m : x.CommissionLkr,
            x.Method == "Cash" ? x.CommissionLkr - real.GetValueOrDefault(x.PaymentId) : 0m,
            x.CommissionVersionId, x.IsSimulated, x.PaidAtUtc!.Value,
            x.Method == "Cash" ? simulated.GetValueOrDefault(x.PaymentId)
                : x.IsSimulated ? x.CommissionLkr : 0m,
            x.Method == "Cash" ? x.CommissionLkr - simulated.GetValueOrDefault(x.PaymentId) : 0m,
            x.IsSimulated ? x.CommissionLkr : 0m)).ToArray();
    }

    public async Task<AllocationView[]> AllocationsAsync(CancellationToken ct)
    {
        var provider = await ProviderAsync(ct);
        return await db.CommissionAllocations.AsNoTracking()
            .Join(db.JobPayments.AsNoTracking(), allocation => allocation.CardPaymentId,
                card => card.PaymentId, (allocation, card) => new { allocation, card })
            .Where(x => x.allocation.ProviderId == provider)
            .OrderByDescending(x => x.allocation.CreatedAtUtc).Select(x => new AllocationView(
                x.allocation.DebtPaymentId, x.allocation.CardPaymentId,
                x.allocation.AmountLkr, x.allocation.CreatedAtUtc, x.card.IsSimulated)).ToArrayAsync(ct);
    }

    public async Task<EarningsView> EarningsAsync(CancellationToken ct)
    {
        var payments = (await ProviderHistoryAsync(ct)).Where(x => x.Status == "Paid").ToArray();
        var history = await CommissionHistoryAsync(ct);
        var cash = payments.Where(x => x.Method == "Cash").ToArray();
        var card = payments.Where(x => x.Method == "Card").ToArray();
        var realPayments = payments.Where(x => !x.IsSimulated).ToArray();
        var simulatedPayments = payments.Where(x => x.IsSimulated).ToArray();
        var commission = realPayments.Sum(x => x.CommissionLkr);
        var realDeductions = card.Where(x => !x.IsSimulated)
            .Sum(x => x.CommissionLkr + x.PreviousCommissionDeductedLkr);
        var simulatedDeductions = card.Where(x => x.IsSimulated)
            .Sum(x => x.CommissionLkr + x.PreviousCommissionDeductedLkr);
        return new(realPayments.Sum(x => x.TotalLkr), cash.Sum(x => x.TotalLkr),
            card.Where(x => !x.IsSimulated).Sum(x => x.TotalLkr),
            realPayments.Sum(x => x.LabourLkr) - commission,
            realPayments.Sum(x => x.TransportLkr), commission, history.Sum(x => x.OutstandingLkr),
            realDeductions, cash.Sum(x => x.TotalLkr)
                + card.Where(x => !x.IsSimulated).Sum(x => x.NetCardEarningsLkr),
            history.Where(x => cash.Any(c => c.PaymentId == x.PaymentId))
                .Sum(x => x.SimulatedRemainingOutstandingLkr),
            simulatedDeductions, card.Where(x => x.IsSimulated).Sum(x => x.NetCardEarningsLkr),
            simulatedPayments.Sum(x => x.TotalLkr),
            card.Where(x => x.IsSimulated).Sum(x => x.TotalLkr),
            simulatedPayments.Sum(x => x.LabourLkr - x.CommissionLkr),
            simulatedPayments.Sum(x => x.CommissionLkr));
    }

    public async Task<JobPayment[]> AdminPaymentsAsync(CancellationToken ct)
    {
        _ = await ActorAsync("admin", "shared", ct);
        return await db.JobPayments.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).Take(100).ToArrayAsync(ct);
    }
}
