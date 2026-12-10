using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Quotations;

public sealed class QuotationProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class QuotationService(AranDbContext db, IHttpContextAccessor context,
    TimeProvider clock, Aran.Api.Modules.NearFix.Bookings.Services.JobLifecycle? lifecycle = null)
{
    public async Task<QuotationResponse> CreateAsync(Guid bookingId,
        CreateQuotationRequest request, CancellationToken ct)
    {
        var actor = await ProviderActorAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await db.Bookings.Include(x => x.Provider)
            .SingleOrDefaultAsync(x => x.BookingId == bookingId, ct)
            ?? throw new QuotationProblem(404, "Booking not found.");
        if (booking.Provider.UserId != actor || booking.ProviderId == Guid.Empty)
            throw new QuotationProblem(403, "Only the assigned provider may submit a quotation.");
        if (booking.Status != BookingStatuses.Accepted)
            throw new QuotationProblem(409, "A quotation can only be submitted for an accepted booking.");
        var job = await db.Jobs.SingleOrDefaultAsync(x => x.BookingId == bookingId, ct)
            ?? throw new QuotationProblem(409, "The accepted booking has no authoritative job.");
        if (job.Status is not (JobStatuses.Pending or JobStatuses.InProgress))
            throw new QuotationProblem(409, "The job is not eligible for quotation.");
        var existing = await db.Quotations.Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.BookingId == bookingId, ct);
        if (existing is not null && existing.Status != QuotationStatuses.Rejected)
            throw new QuotationProblem(409,
                existing.Status == QuotationStatuses.AwaitingApproval
                    ? "A quotation is already awaiting customer approval."
                    : "An approved quotation can only be changed through a separately approved revision workflow.");

        if (request.Items is not { Length: > 0 })
            throw new QuotationProblem(400, "At least one quotation item is required.");
        var now = clock.GetUtcNow().UtcDateTime;
        var totals = new Dictionary<string, decimal>
        {
            [QuotationItemTypes.Labour] = 0m,
            [QuotationItemTypes.Materials] = 0m,
            [QuotationItemTypes.Inspection] = 0m,
            [QuotationItemTypes.Travel] = 0m
        };
        var items = new List<QuotationItem>();
        foreach (var input in request.Items)
        {
            var type = input.ItemType?.Trim();
            var description = input.Description?.Trim();
            if (!QuotationItemTypes.IsValid(type))
                throw new QuotationProblem(400, "Invalid quotation item type.");
            if (string.IsNullOrWhiteSpace(description))
                throw new QuotationProblem(400, "Quotation item descriptions are required.");
            if (input.AmountLkr <= 0m || decimal.Round(input.AmountLkr, 2) != input.AmountLkr
                || input.AmountLkr > 9999999999.99m)
                throw new QuotationProblem(400, "Quotation item amounts must be positive, rounded currency values.");
            totals[type!] += input.AmountLkr;
            items.Add(new QuotationItem
            {
                ItemId = Guid.NewGuid(),
                ItemType = type!,
                Description = description,
                AmountLkr = input.AmountLkr
            });
        }
        var customerTotal = totals.Values.Sum();
        var quotation = existing ?? new Quotation
        {
            QuotationId = Guid.NewGuid(),
            BookingId = bookingId,
            JobId = job.JobId,
            ProviderId = booking.ProviderId,
            CustomerUserId = booking.CustomerUserId,
            SubmittedByUserId = actor,
            SubmittedAtUtc = now
        };
        if (existing is not null)
        {
            db.Set<QuotationItem>().RemoveRange(existing.Items);
            existing.Items.Clear();
            existing.Revision++;
            existing.DecidedByUserId = null;
            existing.DecidedAtUtc = null;
            existing.RejectionReason = null;
        }
        quotation.Status = QuotationStatuses.AwaitingApproval;
        quotation.LabourTotalLkr = totals[QuotationItemTypes.Labour];
        quotation.MaterialsTotalLkr = totals[QuotationItemTypes.Materials];
        quotation.InspectionTotalLkr = totals[QuotationItemTypes.Inspection];
        quotation.TravelTotalLkr = totals[QuotationItemTypes.Travel];
        quotation.CustomerTotalLkr = customerTotal;
        quotation.SubmittedByUserId = actor;
        quotation.SubmittedAtUtc = now;
        quotation.UpdatedAtUtc = now;
        foreach (var item in items)
        {
            item.QuotationId = quotation.QuotationId;
            quotation.Items.Add(item);
        }
        if (existing is null)
            db.Quotations.Add(quotation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ResponseAsync(quotation.QuotationId, ct);
    }

    public async Task<QuotationResponse> ReadAsync(Guid bookingId, CancellationToken ct)
    {
        var identity = await ParticipantActorAsync(ct);
        var quotation = await db.Quotations.Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.BookingId == bookingId, ct)
            ?? throw new QuotationProblem(404, "Quotation not found.");
        if (identity.Customer != quotation.CustomerUserId
            && identity.Provider != quotation.ProviderId)
            throw new QuotationProblem(403, "Quotation access denied.");
        return ToResponse(quotation);
    }

    public async Task<QuotationResponse> DecideAsync(Guid bookingId, bool approve,
        string? reason, CancellationToken ct)
    {
        var actor = await CustomerActorAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var quotation = await db.Quotations.Include(x => x.Items)
            .Include(x => x.Job).Include(x => x.Booking)
            .SingleOrDefaultAsync(x => x.BookingId == bookingId, ct)
            ?? throw new QuotationProblem(404, "Quotation not found.");
        if (quotation.CustomerUserId != actor)
            throw new QuotationProblem(403, "Only the booking customer may decide the quotation.");
        if (quotation.Status != QuotationStatuses.AwaitingApproval)
            throw new QuotationProblem(409, "This quotation is no longer awaiting approval.");
        if (!approve)
        {
            if (reason?.Trim() is not { Length: >= 3 and <= 1000 })
                throw new QuotationProblem(400, "A meaningful rejection reason is required.");
        }
        var now = clock.GetUtcNow().UtcDateTime;
        quotation.Status = approve ? QuotationStatuses.Approved : QuotationStatuses.Rejected;
        quotation.DecidedByUserId = actor;
        quotation.DecidedAtUtc = now;
        quotation.UpdatedAtUtc = now;
        quotation.RejectionReason = approve ? null : reason!.Trim();
        // The customer already confirmed the provider on site; approving the quote is the go-ahead,
        // so the job starts here (the app has no separate Start Work request step).
        if (approve && lifecycle is not null && quotation.Booking.ArrivalVerified
            && quotation.Job.Status == JobStatuses.Pending)
            await lifecycle.StartWithCustomerConsentAsync(quotation.Job, actor, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToResponse(quotation);
    }

    private async Task<QuotationResponse> ResponseAsync(Guid quotationId, CancellationToken ct)
    {
        var quotation = await db.Quotations.Include(x => x.Items)
            .SingleAsync(x => x.QuotationId == quotationId, ct);
        return ToResponse(quotation);
    }

    private static QuotationResponse ToResponse(Quotation x) => new(
        x.QuotationId, x.BookingId, x.JobId, x.ProviderId, x.CustomerUserId,
        x.Status, x.LabourTotalLkr, x.MaterialsTotalLkr, x.InspectionTotalLkr,
        x.TravelTotalLkr, x.CustomerTotalLkr, x.Revision, x.SubmittedAtUtc,
        x.UpdatedAtUtc, x.DecidedAtUtc, x.RejectionReason,
        x.Items.OrderBy(i => i.ItemId).Select(i =>
            new QuotationItemResponse(i.ItemId, i.ItemType, i.Description, i.AmountLkr)).ToArray());

    private async Task<Guid> ProviderActorAsync(CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        var providerId = await db.Providers.Where(x => x.UserId == actor)
            .Select(x => x.ProviderId).SingleOrDefaultAsync(ct);
        if (providerId == Guid.Empty || !await db.UserRoles.AnyAsync(x =>
            x.UserId == actor && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix", ct))
            throw new QuotationProblem(403, "Provider access denied.");
        return actor;
    }

    private async Task<Guid> CustomerActorAsync(CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        if (!await db.UserRoles.AnyAsync(x =>
            x.UserId == actor && x.Role.RoleCode == "normal_user" && x.Role.Scope == "shared", ct))
            throw new QuotationProblem(403, "Customer access denied.");
        return actor;
    }

    private async Task<(Guid Customer, Guid Provider)> ParticipantActorAsync(CancellationToken ct)
    {
        var actor = await IdentityAsync(ct);
        var customer = await db.UserRoles.AnyAsync(x =>
            x.UserId == actor && x.Role.RoleCode == "normal_user" && x.Role.Scope == "shared", ct);
        var providerId = await db.Providers.Where(x => x.UserId == actor)
            .Select(x => (Guid?)x.ProviderId).SingleOrDefaultAsync(ct);
        if (!customer && providerId is null)
            throw new QuotationProblem(403, "Quotation access denied.");
        return (customer ? actor : Guid.Empty, providerId ?? Guid.Empty);
    }

    private async Task<Guid> IdentityAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x =>
                x.UserId == id && x.AccountStatus == "active", ct))
            throw new QuotationProblem(403, "Quotation access denied.");
        return id;
    }
}
