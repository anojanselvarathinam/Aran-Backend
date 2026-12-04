using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Versioned, rule-based advisory screening; it never changes emergency request status.</summary>
public sealed class ScreeningService(
    IScreeningRepository repository,
    AranDbContext db,
    IHttpContextAccessor httpContextAccessor,
    IAuthorizationService authorization,
    IModuleAudit audit,
    TimeProvider clock) : IScreeningService
{
    internal const string CurrentRuleSetVersion = "provisional-1.1";
    private const string AdminPolicy = "SharedAdmin";

    public async Task<ScreeningResultResponse> AdminAnalyzeRequestAsync(
        Guid requestId, AnalyzeScreeningRequest request, Guid trustedAdminUserId,
        CancellationToken cancellationToken = default)
    {
        RequireId(requestId, nameof(requestId));
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);

        var requestType = request.RequestType!.Value;
        if (requestType == ScreeningRequestType.SOS)
            throw new NotSupportedException("SOS screening is unavailable until a trusted shared SOS record and evidence source exist.");

        var reliefRequest = await db.ReliefRequests.AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == requestId, cancellationToken)
            ?? throw new KeyNotFoundException("Relief request was not found.");

        // The persisted request is a trusted identity snapshot, not evidence of credibility.
        // No verified duplicate, location, or information inconsistency provider is currently available.
        var missingRequiredInformation = string.IsNullOrWhiteSpace(reliefRequest.OwnerId)
            || reliefRequest.AffectedPersonCount <= 0
            || string.IsNullOrWhiteSpace(reliefRequest.LocationDescription)
            || reliefRequest.Items.Count == 0
            || reliefRequest.Items.Any(item => string.IsNullOrWhiteSpace(item.ItemName)
                || string.IsNullOrWhiteSpace(item.Category) || string.IsNullOrWhiteSpace(item.Unit)
                || item.Quantity <= 0);
        var snapshot = new TrustedScreeningRequestSnapshot(
            reliefRequest.Id,
            ScreeningRequestType.ReliefRequest,
            EvidenceSufficient: false,
            HasPotentialDuplicateEvidence: false,
            HasLocationInconsistencyEvidence: false,
            HasInformationInconsistencyEvidence: false,
            MissingRequiredInformation: missingRequiredInformation);

        var result = Analyze(requestId, request, trustedAdminUserId, snapshot,
            Array.Empty<TrustedScreeningEvidence>(), CurrentUtcTimestamp());
        await repository.CreateWithFlagsAsync(result, cancellationToken);
        audit.Record("RescueLink.Screening", "request_analyzed", trustedAdminUserId.ToString("D"), result.Id.ToString("D"));
        return ToResponse(result);
    }

    public async Task<IReadOnlyList<ScreeningResultResponse>> AdminGetFlaggedRequestsAsync(
        Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        var pending = await repository.GetPendingHumanReviewAsync(cancellationToken);
        return pending.Select(ToResponse).ToArray();
    }

    public async Task<ScreeningResultResponse> AdminReviewScreeningAsync(
        Guid screeningResultId, ReviewScreeningRequest request, Guid trustedAdminUserId,
        CancellationToken cancellationToken = default)
    {
        RequireId(screeningResultId, nameof(screeningResultId));
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);

        var result = await repository.GetByIdAsync(screeningResultId, cancellationToken)
            ?? throw new KeyNotFoundException("Screening result was not found.");
        var expectedStatus = result.ReviewStatus;
        var expectedCount = result.Reviews.Count;
        var expectedLatest = result.Reviews.OrderByDescending(x => x.ReviewedAtUtc)
            .Select(x => (DateTime?)x.ReviewedAtUtc).FirstOrDefault();
        var now = NextReviewTimestamp(result.AnalyzedAtUtc, expectedLatest);

        Review(result, screeningResultId, request,
            new TrustedScreeningReviewer(screeningResultId, trustedAdminUserId, Authorized: true), now);
        var newReview = result.Reviews.OrderByDescending(x => x.ReviewedAtUtc).First();
        await repository.AppendReviewAtomicallyAsync(
            screeningResultId,
            newReview,
            result.ReviewStatus,
            result.ReviewedAtUtc,
            expectedStatus,
            expectedCount,
            expectedLatest,
            cancellationToken);

        audit.Record("RescueLink.Screening", "screening_reviewed", trustedAdminUserId.ToString("D"), screeningResultId.ToString("D"));
        return ToResponse(result);
    }

    internal static RequestScreeningResult Analyze(Guid requestId, AnalyzeScreeningRequest request, Guid trustedAnalyzerId, TrustedScreeningRequestSnapshot snapshot, IEnumerable<TrustedScreeningEvidence> evidence, DateTime? utcNow = null)
    {
        RequireId(requestId, nameof(requestId)); RequireId(trustedAnalyzerId, nameof(trustedAnalyzerId)); ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(evidence); Validate(request);
        var type = request.RequestType!.Value;
        if (snapshot.RequestId != requestId || snapshot.RequestType != type) throw new ValidationException("Trusted request snapshot does not match the requested ID and type.");
        var now = Utc(utcNow); var trusted = evidence.ToList();
        if (trusted.Any(e => e is null)) throw new ValidationException("Screening evidence cannot contain null entries.");
        if (trusted.Any(e => e.RequestId != requestId || e.RequestType != type)) throw new ValidationException("Screening evidence must be bound to the exact request ID and type.");
        if (trusted.Any(e => !Enum.IsDefined(e.Type))) throw new ValidationException("Screening evidence contains an undefined flag type.");
        var flags = new List<(ScreeningFlagType Type, ScreeningFlagSeverity Severity)>();
        if (snapshot.HasPotentialDuplicateEvidence && trusted.Any(e => e.Type == ScreeningFlagType.PotentialDuplicate && e.IsVerified && e.RelatedRequestId is Guid relatedId && relatedId != Guid.Empty && relatedId != requestId))
            flags.Add((ScreeningFlagType.PotentialDuplicate, ScreeningFlagSeverity.Medium));
        if (snapshot.HasLocationInconsistencyEvidence && trusted.Any(e => e.Type == ScreeningFlagType.LocationInconsistency && e.IsVerified))
            flags.Add((ScreeningFlagType.LocationInconsistency, ScreeningFlagSeverity.Medium));
        if (snapshot.HasInformationInconsistencyEvidence && trusted.Any(e => e.Type == ScreeningFlagType.InformationInconsistency && e.IsVerified))
            flags.Add((ScreeningFlagType.InformationInconsistency, ScreeningFlagSeverity.Low));
        var distinct = flags.DistinctBy(f => f.Type).ToList();
        if (snapshot.EvidenceSufficient && snapshot.MissingRequiredInformation)
            throw new ValidationException("Trusted snapshot has contradictory evidence sufficiency indicators.");
        var sufficientEvidence = snapshot.EvidenceSufficient && !snapshot.MissingRequiredInformation;
        var outcome = distinct.Count > 0
            ? ScreeningOutcome.FlaggedForHumanReview
            : sufficientEvidence
                ? ScreeningOutcome.NoFlagsDetected
                : ScreeningOutcome.InsufficientInformation;
        var reviewStatus = outcome == ScreeningOutcome.NoFlagsDetected ? ScreeningReviewStatus.NotRequired : ScreeningReviewStatus.PendingReview;
        var result = new RequestScreeningResult { Id = Guid.NewGuid(), RequestId = requestId, RequestType = type, Outcome = outcome, ReviewStatus = reviewStatus, RuleSetVersion = CurrentRuleSetVersion, AnalyzedByActorUserId = trustedAnalyzerId, AnalyzedAtUtc = now };
        foreach (var flag in distinct)
        {
            result.Flags.Add(new RequestScreeningFlag { Id = Guid.NewGuid(), ScreeningResultId = result.Id, Type = flag.Type, Severity = flag.Severity, Explanation = Explanation(flag.Type), RelatedRequestId = null, DetectedAtUtc = now });
        }
        return result;
    }

    internal static RequestScreeningResult Review(RequestScreeningResult result, Guid screeningResultId, ReviewScreeningRequest request, TrustedScreeningReviewer reviewer, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(result); ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(reviewer); Validate(request);
        RequireId(screeningResultId, nameof(screeningResultId)); RequireId(reviewer.ReviewerId, nameof(reviewer));
        if (result.Id != screeningResultId || reviewer.ScreeningResultId != screeningResultId || reviewer.ReviewerId == Guid.Empty || !reviewer.Authorized) throw new UnauthorizedAccessException("Reviewer authorization must match this screening result and a nonempty reviewer.");
        if (result.ReviewStatus != ScreeningReviewStatus.PendingReview) throw new InvalidOperationException("Only pending screening reviews may be reviewed.");
        var reason = request.ReviewReason.Trim(); if (reason.Length == 0) throw new ValidationException("Review reason must not be blank.");
        var now = Utc(utcNow); var decision = request.Decision!.Value;
        if (now < result.AnalyzedAtUtc || result.Reviews.Any(previous => previous.ReviewedAtUtc > now))
            throw new ValidationException("Review timestamp cannot precede analysis or a previous review.");
        var review = new RequestScreeningReview { Id = Guid.NewGuid(), ScreeningResultId = result.Id, ReviewerUserId = reviewer.ReviewerId, Decision = decision, ReviewReason = reason, ReviewedAtUtc = now };
        result.Reviews.Add(review);
        if (decision == ScreeningReviewDecision.RequiresFurtherVerification) result.ReviewStatus = ScreeningReviewStatus.PendingReview;
        else { result.ReviewStatus = ScreeningReviewStatus.Reviewed; result.ReviewedAtUtc = now; }
        return result;
    }

    internal static ScreeningResultResponse ToResponse(RequestScreeningResult result) => new()
    {
        Id = result.Id, RequestId = result.RequestId, RequestType = result.RequestType, Outcome = result.Outcome, ReviewStatus = result.ReviewStatus,
        RuleSetVersion = result.RuleSetVersion, AnalyzedAtUtc = result.AnalyzedAtUtc, ReviewedAtUtc = result.ReviewedAtUtc,
        Flags = result.Flags.Select(flag => new ScreeningFlagResponse { Id = flag.Id, Type = flag.Type, Severity = flag.Severity, Explanation = flag.Explanation, DetectedAtUtc = flag.DetectedAtUtc }).ToList(),
        Reviews = result.Reviews.Select(review => new ScreeningReviewResponse { Id = review.Id, Decision = review.Decision, ReviewedAtUtc = review.ReviewedAtUtc }).ToList()
    };

    private static string Explanation(ScreeningFlagType type) => type switch
    {
        ScreeningFlagType.PotentialDuplicate => "Trusted records indicate a possible related request; human review may be appropriate.",
        ScreeningFlagType.LocationInconsistency => "Trusted evidence indicates a possible location inconsistency; this is not a determination.",
        ScreeningFlagType.InformationInconsistency => "Trusted evidence indicates a possible information inconsistency; this is not a determination.",
        ScreeningFlagType.MissingInformation => "Some requested information is unavailable; this does not indicate fraud.",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static void Validate(object instance) { var errors = new List<ValidationResult>(); if (!Validator.TryValidateObject(instance, new ValidationContext(instance), errors, true)) throw new ValidationException(string.Join(" ", errors.Select(e => e.ErrorMessage))); }
    private static void RequireId(Guid id, string name) { if (id == Guid.Empty) throw new ArgumentException("A nonempty trusted ID is required.", name); }
    private static DateTime Utc(DateTime? timestamp) { var value = timestamp ?? DateTime.UtcNow; return value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Timestamp must be UTC."); }

    private async Task RequireAdminAsync(Guid trustedAdminUserId, CancellationToken cancellationToken)
    {
        RequireId(trustedAdminUserId, nameof(trustedAdminUserId));
        cancellationToken.ThrowIfCancellationRequested();
        var principal = httpContextAccessor.HttpContext?.User;
        var subjects = principal?.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (principal is null || subjects is not { Length: 1 }
            || !Guid.TryParse(subjects[0].Value, out var subject)
            || subject == Guid.Empty || subject != trustedAdminUserId)
            throw new UnauthorizedAccessException("A matching authenticated sub claim is required.");
        if (!(await authorization.AuthorizeAsync(principal, null, AdminPolicy)).Succeeded)
            throw new UnauthorizedAccessException("SharedAdmin authorization is required for screening operations.");
    }

    private DateTime CurrentUtcTimestamp() => TruncateToPostgresPrecision(clock.GetUtcNow().UtcDateTime);

    private DateTime NextReviewTimestamp(DateTime analyzedAtUtc, DateTime? latestReviewAtUtc)
    {
        var prior = latestReviewAtUtc is DateTime latest && latest > analyzedAtUtc ? latest : analyzedAtUtc;
        var now = CurrentUtcTimestamp();
        if (now > prior) return now;
        if (prior.Ticks > DateTime.MaxValue.Ticks - 10)
            throw new ValidationException("Screening review timestamp cannot be advanced further.");
        return new DateTime(prior.Ticks + 10, DateTimeKind.Utc);
    }

    private static DateTime TruncateToPostgresPrecision(DateTime value) =>
        new(value.Ticks - value.Ticks % 10, DateTimeKind.Utc);
}

// Evidence contains no personal contact or exact location values; booleans mean evidence was verified upstream.
internal sealed record TrustedScreeningRequestSnapshot(Guid RequestId, ScreeningRequestType RequestType, bool EvidenceSufficient, bool HasPotentialDuplicateEvidence, bool HasLocationInconsistencyEvidence, bool HasInformationInconsistencyEvidence, bool MissingRequiredInformation);
internal sealed record TrustedScreeningEvidence(Guid RequestId, ScreeningRequestType RequestType, ScreeningFlagType Type, bool IsVerified, Guid? RelatedRequestId = null);
internal sealed record TrustedScreeningReviewer(Guid ScreeningResultId, Guid ReviewerId, bool Authorized);
