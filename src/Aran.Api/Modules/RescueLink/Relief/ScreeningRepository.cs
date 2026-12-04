using System.ComponentModel.DataAnnotations;
using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// EF Core persistence for advisory screening records. This repository verifies persisted
/// ReliefRequest identities, but cannot verify SOS identities because no shared SOS entity exists.
/// It never reads or changes request approval, dispatch, or emergency-processing state.
/// </summary>
public sealed class ScreeningRepository(AranDbContext db) : IScreeningRepository
{
    public async Task<RequestScreeningResult?> GetByIdAsync(Guid screeningResultId, CancellationToken cancellationToken = default)
    {
        RequireId(screeningResultId, nameof(screeningResultId));
        var result = await Aggregate().SingleOrDefaultAsync(x => x.Id == screeningResultId, cancellationToken);
        if (result is not null) Normalize(result);
        return result;
    }

    public async Task<IReadOnlyList<RequestScreeningResult>> GetByRequestAsync(
        Guid requestId, ScreeningRequestType requestType, CancellationToken cancellationToken = default)
    {
        ValidateRequestKey(requestId, requestType);
        var results = await Aggregate().Where(x => x.RequestId == requestId && x.RequestType == requestType)
            .OrderByDescending(x => x.AnalyzedAtUtc).ThenByDescending(x => x.Id).ToListAsync(cancellationToken);
        foreach (var result in results) Normalize(result);
        return results;
    }

    public async Task<RequestScreeningResult?> GetLatestByRequestAsync(
        Guid requestId, ScreeningRequestType requestType, CancellationToken cancellationToken = default)
    {
        ValidateRequestKey(requestId, requestType);
        var result = await Aggregate().Where(x => x.RequestId == requestId && x.RequestType == requestType)
            .OrderByDescending(x => x.AnalyzedAtUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (result is not null) Normalize(result);
        return result;
    }

    public async Task<IReadOnlyList<RequestScreeningResult>> GetPendingHumanReviewAsync(CancellationToken cancellationToken = default)
    {
        var results = await Aggregate().Where(x => x.ReviewStatus == ScreeningReviewStatus.PendingReview
                && (x.Outcome == ScreeningOutcome.FlaggedForHumanReview
                    || x.Outcome == ScreeningOutcome.InsufficientInformation))
            .OrderBy(x => x.AnalyzedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var result in results) Normalize(result);
        return results;
    }

    public async Task<IReadOnlyList<RequestScreeningFlag>> GetFlagsAsync(Guid screeningResultId, CancellationToken cancellationToken = default)
    {
        RequireId(screeningResultId, nameof(screeningResultId));
        var flags = await db.RequestScreeningFlags.AsNoTracking().Where(x => x.ScreeningResultId == screeningResultId)
            .OrderBy(x => x.DetectedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var flag in flags) flag.DetectedAtUtc = AsUtc(flag.DetectedAtUtc);
        return flags;
    }

    public async Task<IReadOnlyList<RequestScreeningReview>> GetReviewHistoryAsync(Guid screeningResultId, CancellationToken cancellationToken = default)
    {
        RequireId(screeningResultId, nameof(screeningResultId));
        var reviews = await db.RequestScreeningReviews.AsNoTracking().Where(x => x.ScreeningResultId == screeningResultId)
            .OrderBy(x => x.ReviewedAtUtc).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        foreach (var review in reviews) review.ReviewedAtUtc = AsUtc(review.ReviewedAtUtc);
        return reviews;
    }

    public async Task CreateWithFlagsAsync(RequestScreeningResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateNewResult(result);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await VerifyRequestExistsAsync(result.RequestId, result.RequestType, cancellationToken);
        if (!await db.Users.AsNoTracking().AnyAsync(x => x.UserId == result.AnalyzedByActorUserId, cancellationToken))
            throw new ValidationException("The screening analyzer must be a persisted user.");
        if (await db.RequestScreeningResults.AsNoTracking().AnyAsync(x => x.Id == result.Id, cancellationToken))
            throw new InvalidOperationException("This screening result already exists.");

        db.RequestScreeningResults.Add(result);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task AppendReviewAtomicallyAsync(
        Guid screeningResultId,
        RequestScreeningReview review,
        ScreeningReviewStatus resultingReviewStatus,
        DateTime? finalReviewedAtUtc,
        ScreeningReviewStatus expectedReviewStatus,
        int expectedReviewHistoryCount,
        DateTime? expectedLatestReviewAtUtc,
        CancellationToken cancellationToken = default)
    {
        RequireId(screeningResultId, nameof(screeningResultId));
        ArgumentNullException.ThrowIfNull(review);
        ValidateReviewWrite(screeningResultId, review, resultingReviewStatus, finalReviewedAtUtc,
            expectedReviewStatus, expectedReviewHistoryCount, expectedLatestReviewAtUtc);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var result = await db.RequestScreeningResults.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == screeningResultId, cancellationToken)
            ?? throw new KeyNotFoundException("Screening result was not found.");
        var analyzedAt = AsUtc(result.AnalyzedAtUtc);
        if (result.ReviewStatus != ScreeningReviewStatus.PendingReview || result.ReviewedAtUtc.HasValue)
            throw new DbUpdateConcurrencyException("Screening result is no longer pending review.");
        if (expectedReviewStatus != ScreeningReviewStatus.PendingReview)
            throw new DbUpdateConcurrencyException("Expected screening review status is stale.");

        if (!await db.Users.AsNoTracking().AnyAsync(x => x.UserId == review.ReviewerUserId, cancellationToken))
            throw new ValidationException("The screening reviewer must be a persisted user.");

        var historyQuery = db.RequestScreeningReviews.AsNoTracking().Where(x => x.ScreeningResultId == screeningResultId);
        var actualCount = await historyQuery.CountAsync(cancellationToken);
        var latest = await historyQuery.MaxAsync(x => (DateTime?)x.ReviewedAtUtc, cancellationToken);
        if (latest.HasValue) latest = AsUtc(latest.Value);
        if (actualCount != expectedReviewHistoryCount || latest != expectedLatestReviewAtUtc)
            throw new DbUpdateConcurrencyException("Screening review history changed before this review was saved.");
        if (review.ReviewedAtUtc < analyzedAt || latest.HasValue && review.ReviewedAtUtc < latest.Value)
            throw new ValidationException("Review timestamp cannot precede analysis or previous review history.");

        var update = db.RequestScreeningResults.Where(x => x.Id == screeningResultId
                && x.ReviewStatus == expectedReviewStatus)
            .Where(x => db.RequestScreeningReviews.Count(h => h.ScreeningResultId == x.Id) == expectedReviewHistoryCount);
        update = expectedLatestReviewAtUtc is null
            ? update.Where(x => !db.RequestScreeningReviews.Any(h => h.ScreeningResultId == x.Id))
            : update.Where(x => db.RequestScreeningReviews.Where(h => h.ScreeningResultId == x.Id)
                .Max(h => (DateTime?)h.ReviewedAtUtc) == expectedLatestReviewAtUtc.Value);

        var changed = await update.ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ReviewStatus, resultingReviewStatus)
                .SetProperty(x => x.ReviewedAtUtc, finalReviewedAtUtc), cancellationToken);
        if (changed != 1)
            throw new DbUpdateConcurrencyException("Screening review conflicted with another operation.");

        db.RequestScreeningReviews.Add(review);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private IQueryable<RequestScreeningResult> Aggregate() => db.RequestScreeningResults.AsNoTracking()
        .Include(x => x.Flags).Include(x => x.Reviews);

    private async Task VerifyRequestExistsAsync(Guid requestId, ScreeningRequestType requestType, CancellationToken ct)
    {
        switch (requestType)
        {
            case ScreeningRequestType.ReliefRequest:
                if (!await db.ReliefRequests.AsNoTracking().AnyAsync(x => x.Id == requestId, ct))
                    throw new KeyNotFoundException("Relief request was not found.");
                break;
            case ScreeningRequestType.SOS:
                throw new NotSupportedException("SOS screening persistence is blocked until a trusted shared SOS entity and identity provider are available.");
            default:
                throw new ValidationException("Screening request type is undefined.");
        }
    }

    private static void ValidateNewResult(RequestScreeningResult result)
    {
        RequireId(result.Id, nameof(result.Id));
        ValidateRequestKey(result.RequestId, result.RequestType);
        RequireId(result.AnalyzedByActorUserId, nameof(result.AnalyzedByActorUserId));
        RequireUtc(result.AnalyzedAtUtc, nameof(result.AnalyzedAtUtc));
        if (!Enum.IsDefined(result.Outcome) || !Enum.IsDefined(result.ReviewStatus))
            throw new ValidationException("Screening outcome or review status is undefined.");
        if (string.IsNullOrWhiteSpace(result.RuleSetVersion) || result.RuleSetVersion.Length > 64)
            throw new ValidationException("A rule-set version of at most 64 characters is required.");
        if (result.ReviewedAtUtc.HasValue)
            throw new ValidationException("A new screening result cannot have a completed review timestamp.");
        var requiredStatus = result.Outcome == ScreeningOutcome.NoFlagsDetected
            ? ScreeningReviewStatus.NotRequired : ScreeningReviewStatus.PendingReview;
        if (result.ReviewStatus != requiredStatus)
            throw new ValidationException("Screening outcome and initial review status are inconsistent.");
        if (result.Reviews.Count != 0)
            throw new ValidationException("A new screening result cannot include pre-existing review history.");
        if (result.Flags.Any(flag => flag is null))
            throw new ValidationException("Screening flags cannot contain null entries.");
        if (result.Flags.Select(flag => flag.Type).Distinct().Count() != result.Flags.Count)
            throw new ValidationException("Duplicate screening flag types are not allowed.");
        var substantiveFlags = result.Flags.Any(flag => flag.Type != ScreeningFlagType.MissingInformation);
        if (result.Outcome == ScreeningOutcome.NoFlagsDetected && result.Flags.Count != 0
            || result.Outcome == ScreeningOutcome.FlaggedForHumanReview && !substantiveFlags
            || result.Outcome == ScreeningOutcome.InsufficientInformation && substantiveFlags)
            throw new ValidationException("Screening flags do not match the advisory outcome.");

        foreach (var flag in result.Flags)
        {
            RequireId(flag.Id, nameof(flag.Id));
            if (flag.ScreeningResultId != result.Id)
                throw new ValidationException("Every screening flag must belong to the new result.");
            if (!Enum.IsDefined(flag.Type) || !Enum.IsDefined(flag.Severity))
                throw new ValidationException("Screening flag type or severity is undefined.");
            if (string.IsNullOrWhiteSpace(flag.Explanation) || flag.Explanation.Length > 500)
                throw new ValidationException("Screening flag explanation must be nonblank and at most 500 characters.");
            if (flag.RelatedRequestId == Guid.Empty)
                throw new ValidationException("Related request ID cannot be an empty GUID.");
            RequireUtc(flag.DetectedAtUtc, nameof(flag.DetectedAtUtc));
            if (flag.DetectedAtUtc < result.AnalyzedAtUtc)
                throw new ValidationException("A screening flag cannot predate its analysis.");
        }
    }

    private static void ValidateReviewWrite(Guid screeningResultId, RequestScreeningReview review,
        ScreeningReviewStatus resultingStatus, DateTime? finalReviewedAtUtc,
        ScreeningReviewStatus expectedStatus, int expectedHistoryCount, DateTime? expectedLatest)
    {
        RequireId(review.Id, nameof(review.Id));
        RequireId(review.ScreeningResultId, nameof(review.ScreeningResultId));
        RequireId(review.ReviewerUserId, nameof(review.ReviewerUserId));
        if (review.ScreeningResultId != screeningResultId)
            throw new ValidationException("Review must reference the requested screening result.");
        if (!Enum.IsDefined(review.Decision) || !Enum.IsDefined(resultingStatus) || !Enum.IsDefined(expectedStatus))
            throw new ValidationException("Screening review decision or status is undefined.");
        if (expectedHistoryCount < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedHistoryCount), "Expected review history count cannot be negative.");
        if (expectedLatest.HasValue) RequireUtc(expectedLatest.Value, nameof(expectedLatest));
        if ((expectedHistoryCount == 0) != !expectedLatest.HasValue)
            throw new ValidationException("Expected review history count and latest timestamp are inconsistent.");
        if (string.IsNullOrWhiteSpace(review.ReviewReason) || review.ReviewReason.Length > 1000)
            throw new ValidationException("Review reason must be nonblank and at most 1,000 characters.");
        review.ReviewReason = review.ReviewReason.Trim();
        RequireUtc(review.ReviewedAtUtc, nameof(review.ReviewedAtUtc));

        var continues = review.Decision == ScreeningReviewDecision.RequiresFurtherVerification;
        var requiredStatus = continues ? ScreeningReviewStatus.PendingReview : ScreeningReviewStatus.Reviewed;
        if (resultingStatus != requiredStatus || expectedStatus != ScreeningReviewStatus.PendingReview)
            throw new ValidationException("Review decision and resulting status are inconsistent.");
        if (continues)
        {
            if (finalReviewedAtUtc.HasValue)
                throw new ValidationException("Further verification must not set a final review timestamp.");
        }
        else if (finalReviewedAtUtc != review.ReviewedAtUtc)
        {
            throw new ValidationException("Completed review timestamp must match the review record.");
        }
        if (finalReviewedAtUtc.HasValue) RequireUtc(finalReviewedAtUtc.Value, nameof(finalReviewedAtUtc));
    }

    private static void ValidateRequestKey(Guid requestId, ScreeningRequestType requestType)
    {
        RequireId(requestId, nameof(requestId));
        if (!Enum.IsDefined(requestType)) throw new ArgumentOutOfRangeException(nameof(requestType), "Request type is undefined.");
    }

    private static void RequireId(Guid id, string name)
    {
        if (id == Guid.Empty) throw new ArgumentException("A nonempty GUID is required.", name);
    }

    private static void RequireUtc(DateTime value, string name)
    {
        if (value.Kind != DateTimeKind.Utc) throw new ValidationException($"{name} must be UTC.");
        if (value.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException($"{name} must match PostgreSQL microsecond timestamp precision.");
    }

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Utc
        ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static void Normalize(RequestScreeningResult result)
    {
        result.AnalyzedAtUtc = AsUtc(result.AnalyzedAtUtc);
        if (result.ReviewedAtUtc.HasValue) result.ReviewedAtUtc = AsUtc(result.ReviewedAtUtc.Value);
        foreach (var flag in result.Flags) flag.DetectedAtUtc = AsUtc(flag.DetectedAtUtc);
        foreach (var review in result.Reviews) review.ReviewedAtUtc = AsUtc(review.ReviewedAtUtc);
    }
}
