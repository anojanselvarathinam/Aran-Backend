using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed record AdminPage<T>(T[] Items, int Page, int PageSize, int TotalCount);
public sealed record AdminQuery(int Page = 1, int PageSize = 25, string? Status = null,
    Guid? CustomerId = null, Guid? ProviderId = null, Guid? CategoryId = null,
    DateTime? FromUtc = null, DateTime? ToUtc = null, string? Search = null,
    string? Type = null, string? Method = null, bool? IsSimulated = null,
    Guid? JobId = null, bool? Available = null);
public sealed record AdminCustomer(Guid UserId, string LoginIdentifier, string? DisplayName,
    string AccountStatus, DateTimeOffset RegisteredAt, int Bookings, int Jobs,
    int Complaints, int PublishedRatings);
public sealed record AdminProvider(Guid ProviderId, Guid UserId, string DisplayName,
    string AccountStatus, bool IsActive, string VerificationStatus, bool IsAvailable,
    int Bookings, int Jobs, int Complaints, int PublishedRatings, decimal RealOutstandingCommissionLkr);
public sealed record AdminProviderService(Guid ServiceId, Guid CategoryId, string Name, bool IsActive)
{
    public decimal? FixedLabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
}
public sealed record AdminProviderDetail(AdminProvider Provider, AdminProviderService[] Services,
    Guid[] CategoryIds, decimal? AveragePublishedRating);
public sealed record AdminBooking(Guid BookingId, Guid CustomerUserId, Guid ProviderId, Guid ServiceId,
    Guid CategoryId, string Status, string BookingType, DateTime CreatedAtUtc,
    DateTime PreferredAtUtc, DateTime? CancelledAtUtc, Guid? CancelledByUserId,
    string? Reason, Guid? JobId, bool TransportChargeEligible,
    decimal? AgreedTransportRateLkrPerKm, Guid? TransportRateConsentVersion,
    decimal? AgreedDistanceKm, decimal? AgreedTransportChargeLkr)
{
    public decimal? AgreedLabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
}
public sealed record AdminJob(Guid JobId, Guid BookingId, Guid CustomerUserId, Guid ProviderId,
    Guid CategoryId, string Status, DateTime CreatedAtUtc, DateTime? StartedAtUtc,
    DateTime? WorkCompletedAtUtc, DateTime? ConfirmedAtUtc, DateTime? TerminatedAtUtc,
    Guid? TerminatedByUserId, string? ArrivalStatus, string? StartWorkStatus,
    string? CompletionReviewStatus, Guid? PaymentId, string? PaymentStatus)
{
    public decimal? LabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
}
public sealed record AdminPayment(Guid PaymentId, Guid JobId, Guid ProviderId, Guid CustomerUserId,
    string Method, string Status, bool IsSimulated, decimal LabourLkr, decimal TransportLkr,
    decimal TotalLkr, decimal CommissionLkr, decimal PreviousCommissionDeductedLkr,
    decimal NetCardEarningsLkr, Guid CommissionVersionId, DateTime CreatedAtUtc, DateTime? PaidAtUtc,
    string? ServiceName = null, string? CustomerName = null, string? ProviderName = null,
    string? JobStatus = null, DateTime? CompletedAtUtc = null,
    decimal? QuotedLabourLkr = null, decimal? QuotedMaterialsLkr = null);
public sealed record AdminCommission(Guid PaymentId, Guid JobId, Guid ProviderId,
    Guid RateVersionId, DateTime PaidAtUtc, decimal CalculatedLkr, decimal DueLkr,
    decimal CollectedLkr, decimal RealOutstandingLkr, decimal SimulatedDeductedLkr);
public sealed record AdminFinance(decimal RealPaidLabourLkr, decimal RealPaidTransportLkr,
    decimal RealCommissionCalculatedLkr, decimal RealCommissionCollectedLkr,
    decimal RealOutstandingCommissionLkr, decimal SimulatedCardPaymentsLkr,
    decimal SimulatedCommissionDeductionsLkr, decimal SimulatedProviderEarningsLkr);
public sealed record AdminProviderFinance(Guid ProviderId, AdminFinance Finance,
    decimal RealNetEarningsLkr, int PaidCashReceipts, int PaidSimulatedCards);
public sealed record AdminSummary(int TotalCustomers, int ActiveCustomers, int InactiveCustomers,
    int TotalProviders, int ActiveProviders, int InactiveProviders, int VerifiedProviders,
    int UnverifiedProviders, int AvailableProviders, int BusyProviders,
    Dictionary<string, int> ProviderVerificationStatuses,
    Dictionary<string, int> BookingsByStatus, Dictionary<string, int> BookingsByType,
    Dictionary<string, int> JobsByStatus, int ActiveJobs,
    Dictionary<string, int> ComplaintsByStatus, int SuccessfulRealPayments,
    int FailedPaymentAttempts, int PendingPaymentAttempts, AdminFinance Finance,
    string[] UnavailableMetrics);
public sealed record AdminMonthly(int Year, int Month, int Count, decimal AmountLkr);
public sealed record AdminReport(DateOnly From, DateOnly ToExclusive,
    Dictionary<string, AdminMonthly[]> Series, decimal? CurrentRealOutstandingCommissionLkr = null);

public sealed class AdminNearFixReadService(AranDbContext db, IHttpContextAccessor context)
{
    public async Task CheckAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id
                && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct))
            throw new JobProblem(403, "Admin access denied.");
    }

    private static void Validate(AdminQuery q)
    {
        if (q.Page < 1 || q.PageSize is < 1 or > 100 || (long)(q.Page - 1) * q.PageSize > int.MaxValue
            || q.FromUtc > q.ToUtc || q.Search?.Length > 100)
            throw new JobProblem(400, "Invalid paging or filter range.");
    }

    private static async Task<AdminPage<T>> PageAsync<T>(IQueryable<T> query, AdminQuery q, CancellationToken ct)
        => new(await query.Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToArrayAsync(ct),
            q.Page, q.PageSize, await query.CountAsync(ct));

    private IQueryable<AdminCustomer> CustomersQuery(AdminQuery q, Guid? id = null)
    {
        var query = db.Users.AsNoTracking().Where(u => u.UserRoles.Any(r => r.Role.RoleCode == "normal_user"
            && r.Role.Scope == "shared") && db.Bookings.Any(b => b.CustomerUserId == u.UserId));
        if (id is not null) query = query.Where(x => x.UserId == id);
        // The shared normal_user role alone is not NearFix membership. A booking establishes it.
        if (q.Status is not null) query = query.Where(x => x.AccountStatus == q.Status);
        if (q.Search is not null) query = query.Where(x => x.LoginIdentifier.Contains(q.Search)
            || x.Profile != null && x.Profile.DisplayName.Contains(q.Search));
        if (q.FromUtc is not null) query = query.Where(x => x.CreatedAt >= new DateTimeOffset(q.FromUtc.Value));
        if (q.ToUtc is not null) query = query.Where(x => x.CreatedAt < new DateTimeOffset(q.ToUtc.Value));
        return query.OrderBy(x => x.UserId)
            .Select(x => new AdminCustomer(x.UserId, x.LoginIdentifier,
                x.Profile == null ? null : x.Profile.DisplayName, x.AccountStatus, x.CreatedAt,
                db.Bookings.Count(b => b.CustomerUserId == x.UserId),
                db.Jobs.Count(j => j.Booking.CustomerUserId == x.UserId),
                db.NearFixComplaints.Count(c => c.ComplainantUserId == x.UserId),
                db.JobRatings.Count(r => r.ReviewedUserId == x.UserId
                    && r.PublishedAtUtc != null && r.ModerationStatus != "Hidden")));
    }

    public async Task<AdminPage<AdminCustomer>> CustomersAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        if (q.Status is not null && q.Status is not ("active" or "inactive"))
            throw new JobProblem(400, "Invalid account status.");
        return await PageAsync(CustomersQuery(q), q, ct);
    }

    public async Task<AdminCustomer> CustomerAsync(Guid id, CancellationToken ct)
    {
        await CheckAsync(ct);
        return await CustomersQuery(new AdminQuery(), id).SingleOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Customer not found.");
    }

    private IQueryable<AdminProvider> ProvidersQuery(AdminQuery q, Guid? id = null)
    {
        var query = db.Providers.AsNoTracking().Join(db.Users.AsNoTracking(), p => p.UserId,
            u => u.UserId, (p, u) => new { p, u })
            .Where(x => db.UserRoles.Any(r => r.UserId == x.u.UserId
                && r.Role.RoleCode == "service_provider" && r.Role.Scope == "nearfix"));
        if (id is not null) query = query.Where(x => x.p.ProviderId == id);
        if (q.Status is not null) query = query.Where(x => x.u.AccountStatus == q.Status);
        if (q.Type is not null)
        {
            var verification = Enum.Parse<ProviderVerificationStatus>(q.Type);
            query = query.Where(x => x.p.VerificationStatus == verification);
        }
        if (q.Available is not null) query = query.Where(x => x.p.IsAvailable == q.Available);
        if (q.CategoryId is not null) query = query.Where(x => x.p.Categories.Any(c => c.CategoryId == q.CategoryId));
        if (q.Search is not null) query = query.Where(x => x.p.DisplayName.Contains(q.Search)
            || x.u.LoginIdentifier.Contains(q.Search));
        return query.OrderBy(x => x.p.DisplayName).ThenBy(x => x.p.ProviderId)
            .Select(x => new AdminProvider(x.p.ProviderId, x.u.UserId, x.p.DisplayName,
                x.u.AccountStatus, x.p.IsActive, x.p.VerificationStatus.ToString(), x.p.IsAvailable,
                db.Bookings.Count(b => b.ProviderId == x.p.ProviderId),
                db.Jobs.Count(j => j.ProviderId == x.p.ProviderId),
                db.NearFixComplaints.Count(c => c.JobId != null
                    && db.Jobs.Any(j => j.JobId == c.JobId && j.ProviderId == x.p.ProviderId)),
                db.JobRatings.Count(r => r.ProviderId == x.p.ProviderId
                    && r.Direction == "CustomerToProvider" && r.PublishedAtUtc != null
                    && r.ModerationStatus != "Hidden"),
                (db.JobPayments.Where(p => p.ProviderId == x.p.ProviderId && p.Status == "Paid"
                    && !p.IsSimulated && p.Method == "Cash").Sum(p => (decimal?)p.CommissionLkr) ?? 0m)
                - (db.CommissionAllocations.Where(a => a.ProviderId == x.p.ProviderId
                    && db.JobPayments.Any(p => p.PaymentId == a.CardPaymentId && !p.IsSimulated))
                    .Sum(a => (decimal?)a.AmountLkr) ?? 0m)));
    }

    public async Task<AdminPage<AdminProvider>> ProvidersAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        if (q.Status is not null && q.Status is not ("active" or "inactive"))
            throw new JobProblem(400, "Invalid account status.");
        if (q.Type is not null && q.Type is not ("Pending" or "Verified" or "Rejected"))
            throw new JobProblem(400, "Invalid verification status.");
        return await PageAsync(ProvidersQuery(q), q, ct);
    }

    public async Task<AdminProvider> ProviderAsync(Guid id, CancellationToken ct)
    {
        await CheckAsync(ct);
        return await ProvidersQuery(new AdminQuery(), id).SingleOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Provider not found.");
    }

    public async Task<AdminProviderDetail> ProviderDetailAsync(Guid id, CancellationToken ct)
    {
        var provider = await ProviderAsync(id, ct);
        var services = await db.ProviderServices.AsNoTracking().Where(x => x.ProviderId == id)
            .OrderBy(x => x.Service.Name).Select(x => new AdminProviderService(x.ServiceId,
                x.Service.CategoryId, x.Service.Name, x.IsActive)
                { FixedLabourChargeLkr = x.Service.FixedLabourChargeLkr,
                    LabourPriceVersionId = x.Service.LabourPriceVersionId }).ToArrayAsync(ct);
        var categories = await db.ProviderCategories.AsNoTracking().Where(x => x.ProviderId == id)
            .Select(x => x.CategoryId).ToArrayAsync(ct);
        var average = await db.JobRatings.AsNoTracking().Where(x => x.ProviderId == id
            && x.Direction == "CustomerToProvider" && x.PublishedAtUtc != null
            && x.ModerationStatus != "Hidden").AverageAsync(x => (double?)x.Stars, ct);
        return new(provider, services, categories, (decimal?)average);
    }

    private IQueryable<AdminBooking> BookingsQuery(AdminQuery q, Guid? id = null)
    {
        var query = db.Bookings.AsNoTracking().AsQueryable();
        if (id is not null) query = query.Where(x => x.BookingId == id);
        if (q.Status is not null) query = query.Where(x => x.Status == q.Status);
        if (q.Type is not null) query = query.Where(x => x.BookingType == q.Type);
        if (q.CustomerId is not null) query = query.Where(x => x.CustomerUserId == q.CustomerId);
        if (q.ProviderId is not null) query = query.Where(x => x.ProviderId == q.ProviderId);
        if (q.CategoryId is not null) query = query.Where(x => x.Service.CategoryId == q.CategoryId);
        if (q.FromUtc is not null) query = query.Where(x => x.CreatedAtUtc >= q.FromUtc);
        if (q.ToUtc is not null) query = query.Where(x => x.CreatedAtUtc < q.ToUtc);
        return query.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.BookingId)
            .Select(x => new AdminBooking(x.BookingId, x.CustomerUserId, x.ProviderId,
                x.ServiceId, x.Service.CategoryId, x.Status, x.BookingType, x.CreatedAtUtc,
                x.PreferredAtUtc, x.CancelledAtUtc, x.CancelledByUserId, x.Reason,
                db.Jobs.Where(j => j.BookingId == x.BookingId).Select(j => (Guid?)j.JobId).FirstOrDefault(),
                x.TransportChargeEligible, x.AgreedTransportRateLkrPerKm,
                x.TransportRateConsentVersion, x.AgreedDistanceKm, x.AgreedTransportChargeLkr)
                { AgreedLabourChargeLkr = x.AgreedLabourChargeLkr,
                    LabourPriceVersionId = x.LabourPriceVersionId });
    }

    public async Task<AdminPage<AdminBooking>> BookingsAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        if (q.Status is not null && q.Status is not ("Pending" or "Accepted" or "Rejected"
            or "Cancelled" or "Expired" or "Terminated")) throw new JobProblem(400, "Invalid booking status.");
        if (q.Type is not null && q.Type is not ("Advance" or "SameDay" or "Instant" or "Legacy"))
            throw new JobProblem(400, "Invalid booking type.");
        return await PageAsync(BookingsQuery(q), q, ct);
    }

    public async Task<AdminBooking> BookingAsync(Guid id, CancellationToken ct)
    {
        await CheckAsync(ct);
        return await BookingsQuery(new AdminQuery(), id).SingleOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Booking not found.");
    }

    public async Task<BookingStatusHistory[]> BookingHistoryAsync(Guid id, CancellationToken ct)
    {
        _ = await BookingAsync(id, ct);
        return await db.BookingStatusHistory.AsNoTracking().Where(x => x.BookingId == id)
            .OrderBy(x => x.CreatedAtUtc).ToArrayAsync(ct);
    }

    private IQueryable<AdminJob> JobsQuery(AdminQuery q, Guid? id = null)
    {
        var query = db.Jobs.AsNoTracking().AsQueryable();
        if (id is not null) query = query.Where(x => x.JobId == id);
        if (q.Status is not null) query = query.Where(x => x.Status == q.Status);
        if (q.CustomerId is not null) query = query.Where(x => x.Booking.CustomerUserId == q.CustomerId);
        if (q.ProviderId is not null) query = query.Where(x => x.ProviderId == q.ProviderId);
        if (q.CategoryId is not null) query = query.Where(x => x.Booking.Service.CategoryId == q.CategoryId);
        if (q.FromUtc is not null) query = query.Where(x => x.CreatedAtUtc >= q.FromUtc);
        if (q.ToUtc is not null) query = query.Where(x => x.CreatedAtUtc < q.ToUtc);
        return query.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.JobId)
            .Select(x => new AdminJob(x.JobId, x.BookingId, x.Booking.CustomerUserId,
                x.ProviderId, x.Booking.Service.CategoryId, x.Status, x.CreatedAtUtc,
                x.StartedAtUtc, x.WorkCompletedAtUtc, x.ConfirmedAtUtc, x.TerminatedAtUtc,
                x.TerminatedByUserId,
                db.ArrivalReports.Where(a => a.JobId == x.JobId).Select(a => a.Status).FirstOrDefault(),
                db.StartWorkRequests.Where(s => s.JobId == x.JobId).Select(s => s.Status).FirstOrDefault(),
                db.CompletionReviews.Where(r => r.JobId == x.JobId).Select(r => r.Status).FirstOrDefault(),
                db.JobPayments.Where(p => p.JobId == x.JobId).OrderByDescending(p => p.CreatedAtUtc)
                    .Select(p => (Guid?)p.PaymentId).FirstOrDefault(),
                db.JobPayments.Where(p => p.JobId == x.JobId).OrderByDescending(p => p.CreatedAtUtc)
                    .Select(p => p.Status).FirstOrDefault())
                { LabourChargeLkr = db.JobFinancialAmounts.Where(a => a.JobId == x.JobId)
                    .Select(a => (decimal?)a.LabourLkr).FirstOrDefault(),
                    LabourPriceVersionId = db.JobFinancialAmounts.Where(a => a.JobId == x.JobId)
                        .Select(a => (Guid?)a.LabourPriceVersionId).FirstOrDefault() });
    }

    public async Task<AdminPage<AdminJob>> JobsAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        if (q.Status is not null && q.Status is not ("Pending" or "InProgress"
            or "AwaitingConfirmation" or "Disputed" or "Completed" or "Cancelled" or "Terminated"))
            throw new JobProblem(400, "Invalid job status.");
        return await PageAsync(JobsQuery(q), q, ct);
    }

    public async Task<AdminJob> JobAsync(Guid id, CancellationToken ct)
    {
        await CheckAsync(ct);
        return await JobsQuery(new AdminQuery(), id).SingleOrDefaultAsync(ct)
            ?? throw new JobProblem(404, "Job not found.");
    }

    public async Task<JobStatusHistory[]> JobHistoryAsync(Guid id, CancellationToken ct)
    {
        _ = await JobAsync(id, ct);
        return await db.JobStatusHistory.AsNoTracking().Where(x => x.JobId == id)
            .OrderBy(x => x.CreatedAtUtc).ToArrayAsync(ct);
    }

    private IQueryable<JobPayment> PaymentsQuery(AdminQuery q)
    {
        var query = db.JobPayments.AsNoTracking().AsQueryable();
        if (q.Status is not null) query = query.Where(x => x.Status == q.Status);
        if (q.Method is not null) query = query.Where(x => x.Method == q.Method);
        if (q.CustomerId is not null) query = query.Where(x => x.CustomerUserId == q.CustomerId);
        if (q.ProviderId is not null) query = query.Where(x => x.ProviderId == q.ProviderId);
        if (q.JobId is not null) query = query.Where(x => x.JobId == q.JobId);
        if (q.IsSimulated is not null) query = query.Where(x => x.IsSimulated == q.IsSimulated);
        if (q.FromUtc is not null) query = query.Where(x => x.CreatedAtUtc >= q.FromUtc);
        if (q.ToUtc is not null) query = query.Where(x => x.CreatedAtUtc < q.ToUtc);
        return query;
    }

    public async Task<AdminPage<AdminPayment>> PaymentsAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        if (q.Status is not null && q.Status is not ("Paid" or "Failed" or "Pending" or "AwaitingCashConfirmation"))
            throw new JobProblem(400, "Invalid payment status.");
        if (q.Method is not null && q.Method is not ("Cash" or "Card"))
            throw new JobProblem(400, "Invalid payment method.");
        var query = PaymentsQuery(q).OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.PaymentId)
            .Select(x => new AdminPayment(x.PaymentId, x.JobId, x.ProviderId, x.CustomerUserId,
                x.Method, x.Status, x.IsSimulated, x.LabourLkr, x.TransportLkr, x.TotalLkr,
                x.CommissionLkr, x.PreviousCommissionDeductedLkr, x.NetCardEarningsLkr,
                x.CommissionVersionId, x.CreatedAtUtc, x.PaidAtUtc,
                x.Job.Booking.Service.Name,
                db.Users.Where(u => u.UserId == x.CustomerUserId)
                    .Select(u => u.Profile == null ? null : u.Profile.DisplayName).FirstOrDefault(),
                x.Job.Booking.Provider.DisplayName,
                x.Job.Status,
                x.Job.ConfirmedAtUtc ?? x.Job.AdminVerifiedAtUtc,
                // Labour vs materials as approved on the quotation (labour is the commission base).
                db.Quotations.Where(qt => qt.JobId == x.JobId && qt.Status == "Approved")
                    .Select(qt => (decimal?)qt.LabourTotalLkr).FirstOrDefault(),
                db.Quotations.Where(qt => qt.JobId == x.JobId && qt.Status == "Approved")
                    .Select(qt => (decimal?)(qt.MaterialsTotalLkr + qt.InspectionTotalLkr)).FirstOrDefault()));
        return await PageAsync(query, q, ct);
    }

    public async Task<AdminPage<AdminCommission>> CommissionsAsync(AdminQuery q, CancellationToken ct)
    {
        await CheckAsync(ct); Validate(q);
        var query = PaymentsQuery(q).Where(x => x.Status == "Paid")
            .OrderByDescending(x => x.PaidAtUtc).ThenBy(x => x.PaymentId)
            .Select(x => new AdminCommission(x.PaymentId, x.JobId, x.ProviderId,
                x.CommissionVersionId, x.PaidAtUtc!.Value, x.CommissionLkr,
                !x.IsSimulated ? x.CommissionLkr : 0m,
                !x.IsSimulated && x.Method == "Card" ? x.CommissionLkr
                    : !x.IsSimulated && x.Method == "Cash"
                        ? (db.CommissionAllocations.Where(a => a.DebtPaymentId == x.PaymentId
                            && db.JobPayments.Any(p => p.PaymentId == a.CardPaymentId && !p.IsSimulated))
                            .Sum(a => (decimal?)a.AmountLkr) ?? 0m) : 0m,
                !x.IsSimulated && x.Method == "Cash" ? x.CommissionLkr
                    - (db.CommissionAllocations.Where(a => a.DebtPaymentId == x.PaymentId
                        && db.JobPayments.Any(p => p.PaymentId == a.CardPaymentId && !p.IsSimulated))
                        .Sum(a => (decimal?)a.AmountLkr) ?? 0m) : 0m,
                x.IsSimulated ? x.CommissionLkr + x.PreviousCommissionDeductedLkr
                    : x.Method == "Cash" ? (db.CommissionAllocations.Where(a => a.DebtPaymentId == x.PaymentId
                        && db.JobPayments.Any(p => p.PaymentId == a.CardPaymentId && p.IsSimulated))
                        .Sum(a => (decimal?)a.AmountLkr) ?? 0m) : 0m));
        return await PageAsync(query, q, ct);
    }

    private async Task<AdminFinance> FinanceCoreAsync(Guid? providerId, CancellationToken ct)
    {
        var paid = db.JobPayments.AsNoTracking().Where(x => x.Status == "Paid"
            && (providerId == null || x.ProviderId == providerId));
        var real = paid.Where(x => !x.IsSimulated);
        var simulated = paid.Where(x => x.IsSimulated);
        var collected = await real.Where(x => x.Method == "Card")
            .SumAsync(x => (decimal?)x.CommissionLkr, ct) ?? 0m;
        collected += await db.CommissionAllocations.AsNoTracking()
            .Where(x => (providerId == null || x.ProviderId == providerId)
                && db.JobPayments.Any(p => p.PaymentId == x.CardPaymentId && !p.IsSimulated))
            .SumAsync(x => (decimal?)x.AmountLkr, ct) ?? 0m;
        var calculated = await real.SumAsync(x => (decimal?)x.CommissionLkr, ct) ?? 0m;
        return new(await real.SumAsync(x => (decimal?)x.LabourLkr, ct) ?? 0m,
            await real.SumAsync(x => (decimal?)x.TransportLkr, ct) ?? 0m,
            calculated, collected, Math.Max(0m, calculated - collected),
            await simulated.Where(x => x.Method == "Card").SumAsync(x => (decimal?)x.TotalLkr, ct) ?? 0m,
            await simulated.SumAsync(x => (decimal?)(x.CommissionLkr + x.PreviousCommissionDeductedLkr), ct) ?? 0m,
            await simulated.Where(x => x.Method == "Card").SumAsync(x => (decimal?)x.NetCardEarningsLkr, ct) ?? 0m);
    }

    public async Task<AdminFinance> FinanceAsync(CancellationToken ct)
    {
        await CheckAsync(ct);
        return await FinanceCoreAsync(null, ct);
    }

    public async Task<AdminProviderFinance> ProviderFinanceAsync(Guid id, CancellationToken ct)
    {
        _ = await ProviderAsync(id, ct);
        var finance = await FinanceCoreAsync(id, ct);
        var paid = db.JobPayments.AsNoTracking().Where(x => x.ProviderId == id && x.Status == "Paid");
        return new(id, finance, finance.RealPaidLabourLkr + finance.RealPaidTransportLkr
            - finance.RealCommissionCalculatedLkr,
            await paid.CountAsync(x => x.Method == "Cash" && !x.IsSimulated, ct),
            await paid.CountAsync(x => x.Method == "Card" && x.IsSimulated, ct));
    }

    public async Task<AdminPage<AdminProviderFinance>> OutstandingAsync(AdminQuery q, CancellationToken ct)
    {
        var providers = await ProvidersAsync(q, ct);
        var items = new List<AdminProviderFinance>();
        foreach (var provider in providers.Items)
            items.Add(await ProviderFinanceAsync(provider.ProviderId, ct));
        return new(items.ToArray(), q.Page, q.PageSize, providers.TotalCount);
    }

    public async Task<AdminSummary> SummaryAsync(CancellationToken ct)
    {
        await CheckAsync(ct);
        var customers = db.Users.AsNoTracking().Where(x => x.UserRoles.Any(r => r.Role.RoleCode == "normal_user"
            && r.Role.Scope == "shared") && db.Bookings.Any(b => b.CustomerUserId == x.UserId));
        var providers = db.Providers.AsNoTracking().Join(db.Users.AsNoTracking(), p => p.UserId,
            u => u.UserId, (p, u) => new { p, u });
        var verification = await db.Providers.AsNoTracking().GroupBy(x => x.VerificationStatus)
            .Select(x => new { x.Key, Count = x.Count() }).ToListAsync(ct);
        var bookings = await db.Bookings.AsNoTracking().GroupBy(x => x.Status)
            .Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var types = await db.Bookings.AsNoTracking().GroupBy(x => x.BookingType)
            .Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var jobs = await db.Jobs.AsNoTracking().GroupBy(x => x.Status)
            .Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var complaints = await db.NearFixComplaints.AsNoTracking().GroupBy(x => x.Status)
            .Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        foreach (var status in new[] { "Pending", "Accepted", "Rejected", "Cancelled", "Expired", "Terminated" })
            bookings.TryAdd(status, 0);
        foreach (var type in new[] { "Advance", "SameDay", "Instant" }) types.TryAdd(type, 0);
        foreach (var status in new[] { "Pending", "InProgress", "AwaitingConfirmation", "Disputed",
            "Completed", "Cancelled", "Terminated" }) jobs.TryAdd(status, 0);
        foreach (var status in new[] { "Pending", "UnderReview", "Resolved", "Rejected" })
            complaints.TryAdd(status, 0);
        var counts = verification.ToDictionary(x => x.Key.ToString(), x => x.Count);
        foreach (var status in new[] { "Pending", "Verified", "Rejected" }) counts.TryAdd(status, 0);
        var customerCounts = await customers.GroupBy(_ => 1).Select(g => new {
            Total = g.Count(), Active = g.Count(x => x.AccountStatus == "active"),
            Inactive = g.Count(x => x.AccountStatus != "active")
        }).SingleOrDefaultAsync(ct);
        var paymentCounts = await db.JobPayments.AsNoTracking().GroupBy(_ => 1).Select(g => new {
            Paid = g.Count(x => x.Status == "Paid" && !x.IsSimulated),
            Failed = g.Count(x => x.Status == "Failed"),
            Pending = g.Count(x => x.Status == "Pending" || x.Status == "AwaitingCashConfirmation")
        }).SingleOrDefaultAsync(ct);
        return new(customerCounts?.Total ?? 0, customerCounts?.Active ?? 0,
            customerCounts?.Inactive ?? 0,
            await providers.CountAsync(ct),
            await providers.CountAsync(x => x.u.AccountStatus == "active" && x.p.IsActive, ct),
            await providers.CountAsync(x => x.u.AccountStatus != "active" || !x.p.IsActive, ct),
            counts["Verified"], counts["Pending"] + counts["Rejected"],
            await providers.CountAsync(x => x.p.IsAvailable && x.p.IsActive && x.u.AccountStatus == "active"
                && !db.Jobs.Any(j => j.ProviderId == x.p.ProviderId && (j.Status == "Pending"
                    || j.Status == "InProgress" || j.Status == "AwaitingConfirmation" || j.Status == "Disputed")), ct),
            await providers.CountAsync(x => x.p.IsActive && x.u.AccountStatus == "active"
                && db.Jobs.Any(j => j.ProviderId == x.p.ProviderId && (j.Status == "Pending"
                    || j.Status == "InProgress" || j.Status == "AwaitingConfirmation" || j.Status == "Disputed")), ct),
            counts, bookings, types, jobs,
            jobs["Pending"] + jobs["InProgress"] + jobs["AwaitingConfirmation"] + jobs["Disputed"],
            complaints, paymentCounts?.Paid ?? 0,
            paymentCounts?.Failed ?? 0,
            paymentCounts?.Pending ?? 0,
            await FinanceCoreAsync(null, ct),
            ["NearFix customer registration cannot be distinguished from other shared normal_user accounts before NearFix activity.",
             "Actual transport fees require road-distance integration.",
             "New final labour authorization remains undecided."]);
    }

    public async Task<AdminMonthly[]> MonthlyAsync(string metric, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        await CheckAsync(ct);
        if (fromUtc >= toUtc || (toUtc - fromUtc).TotalDays > 3660)
            throw new JobProblem(400, "Invalid report range.");
        // Sri Lanka is UTC+05:30 throughout the supported reporting period.
        if (metric == "bookings")
            return await db.Bookings.AsNoTracking().Where(x => x.CreatedAtUtc >= fromUtc && x.CreatedAtUtc < toUtc)
                .GroupBy(x => new { Year = x.CreatedAtUtc.AddMinutes(330).Year,
                    Month = x.CreatedAtUtc.AddMinutes(330).Month })
                .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), 0m)).ToArrayAsync(ct);
        if (metric == "jobs")
            return await db.Jobs.AsNoTracking().Where(x => x.ConfirmedAtUtc >= fromUtc && x.ConfirmedAtUtc < toUtc)
                .GroupBy(x => new { Year = x.ConfirmedAtUtc!.Value.AddMinutes(330).Year,
                    Month = x.ConfirmedAtUtc!.Value.AddMinutes(330).Month })
                .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), 0m)).ToArrayAsync(ct);
        if (metric == "finance")
            return await db.JobPayments.AsNoTracking().Where(x => x.Status == "Paid"
                && !x.IsSimulated && x.PaidAtUtc >= fromUtc && x.PaidAtUtc < toUtc)
                .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                    Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
                .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.TotalLkr)))
                .ToArrayAsync(ct);
        throw new JobProblem(400, "Unknown report metric.");
    }

    private static (DateTime Start, DateTime End) ReportRange(DateOnly from, DateOnly toExclusive)
    {
        if (from == default || toExclusive <= from || toExclusive.DayNumber - from.DayNumber > 3660)
            throw new JobProblem(400, "Invalid Sri Lanka report date range.");
        return (DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue).AddMinutes(-330), DateTimeKind.Utc),
            DateTime.SpecifyKind(toExclusive.ToDateTime(TimeOnly.MinValue).AddMinutes(-330), DateTimeKind.Utc));
    }

    public async Task<AdminReport> BookingReportAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct)
    {
        await CheckAsync(ct);
        var (start, end) = ReportRange(from, toExclusive);
        var created = await MonthlyAsync("bookings", start, end, ct);
        var cancelled = await db.Bookings.AsNoTracking()
            .Where(x => x.CancelledAtUtc >= start && x.CancelledAtUtc < end)
            .GroupBy(x => new { Year = x.CancelledAtUtc!.Value.AddMinutes(330).Year,
                Month = x.CancelledAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), 0m)).ToArrayAsync(ct);
        return new(from, toExclusive, new() { ["createdAtUtc"] = created,
            ["cancelledAtUtc"] = cancelled });
    }

    public async Task<AdminReport> JobReportAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct)
    {
        await CheckAsync(ct);
        var (start, end) = ReportRange(from, toExclusive);
        var completed = await MonthlyAsync("jobs", start, end, ct);
        var terminated = await db.Jobs.AsNoTracking()
            .Where(x => x.TerminatedAtUtc >= start && x.TerminatedAtUtc < end)
            .GroupBy(x => new { Year = x.TerminatedAtUtc!.Value.AddMinutes(330).Year,
                Month = x.TerminatedAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), 0m)).ToArrayAsync(ct);
        var complaints = await db.NearFixComplaints.AsNoTracking()
            .Where(x => x.CreatedAtUtc >= start && x.CreatedAtUtc < end)
            .GroupBy(x => new { Year = x.CreatedAtUtc.AddMinutes(330).Year,
                Month = x.CreatedAtUtc.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), 0m)).ToArrayAsync(ct);
        return new(from, toExclusive, new() { ["confirmedAtUtc"] = completed,
            ["terminatedAtUtc"] = terminated, ["complaintCreatedAtUtc"] = complaints });
    }

    public async Task<AdminReport> FinanceReportAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct)
    {
        await CheckAsync(ct);
        var (start, end) = ReportRange(from, toExclusive);
        var paid = db.JobPayments.AsNoTracking().Where(x => x.Status == "Paid"
            && x.PaidAtUtc >= start && x.PaidAtUtc < end);
        var real = await paid.Where(x => !x.IsSimulated)
            .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.TotalLkr)))
            .ToArrayAsync(ct);
        var calculated = await paid.Where(x => !x.IsSimulated)
            .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.CommissionLkr)))
            .ToArrayAsync(ct);
        var simulated = await paid.Where(x => x.IsSimulated)
            .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.TotalLkr)))
            .ToArrayAsync(ct);
        var simulatedEarnings = await paid.Where(x => x.IsSimulated && x.Method == "Card")
            .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.NetCardEarningsLkr)))
            .ToArrayAsync(ct);
        var cardCollected = await paid.Where(x => !x.IsSimulated && x.Method == "Card")
            .GroupBy(x => new { Year = x.PaidAtUtc!.Value.AddMinutes(330).Year,
                Month = x.PaidAtUtc!.Value.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(p => p.CommissionLkr)))
            .ToArrayAsync(ct);
        var allocations = await db.CommissionAllocations.AsNoTracking()
            .Where(x => x.CreatedAtUtc >= start && x.CreatedAtUtc < end
                && db.JobPayments.Any(p => p.PaymentId == x.CardPaymentId && !p.IsSimulated))
            .GroupBy(x => new { Year = x.CreatedAtUtc.AddMinutes(330).Year,
                Month = x.CreatedAtUtc.AddMinutes(330).Month })
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Count(), x.Sum(a => a.AmountLkr)))
            .ToArrayAsync(ct);
        var collected = cardCollected.Concat(allocations).GroupBy(x => (x.Year, x.Month))
            .Select(x => new AdminMonthly(x.Key.Year, x.Key.Month, x.Sum(a => a.Count),
                x.Sum(a => a.AmountLkr))).OrderBy(x => x.Year).ThenBy(x => x.Month).ToArray();
        return new(from, toExclusive, new() { ["realPaidAtUtc"] = real,
            ["realCommissionCalculatedAtPaidUtc"] = calculated,
            ["realCommissionCollectedAtUtc"] = collected,
            ["simulatedPaidAtUtc"] = simulated,
            ["simulatedProviderEarningsAtPaidUtc"] = simulatedEarnings },
            (await FinanceCoreAsync(null, ct)).RealOutstandingCommissionLkr);
    }
}
