namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Persistence contract for advisory request screening. Request identity always consists of both
/// request ID and request type. Repository entities must be mapped to privacy-safe DTOs before
/// returning through APIs; related request IDs, actor identities, and private review reasons are
/// restricted data. Screening outcomes are not emergency priorities and never govern SOS processing.
/// </summary>
public interface IScreeningRepository
{
    /// <summary>Retrieves a complete screening aggregate with its flags and chronological review history, or null.</summary>
    Task<RequestScreeningResult?> GetByIdAsync(Guid screeningResultId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves all analysis records matching both request ID and request type.</summary>
    Task<IReadOnlyList<RequestScreeningResult>> GetByRequestAsync(Guid requestId, ScreeningRequestType requestType, CancellationToken cancellationToken = default);

    /// <summary>Retrieves the latest analysis for the exact request ID and type, or null.</summary>
    Task<RequestScreeningResult?> GetLatestByRequestAsync(Guid requestId, ScreeningRequestType requestType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves complete screening aggregates pending human review, including both
    /// FlaggedForHumanReview and InsufficientInformation outcomes.
    /// </summary>
    Task<IReadOnlyList<RequestScreeningResult>> GetPendingHumanReviewAsync(CancellationToken cancellationToken = default);

    /// <summary>Retrieves flags for one screening result.</summary>
    Task<IReadOnlyList<RequestScreeningFlag>> GetFlagsAsync(Guid screeningResultId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves review history in chronological UTC order.</summary>
    Task<IReadOnlyList<RequestScreeningReview>> GetReviewHistoryAsync(Guid screeningResultId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically creates a screening result and its generated flags. Preserve rule-set version,
    /// server-generated IDs and UTC timestamps; retain prior analysis records; prevent duplicate
    /// persistence of the same result and report conflicts rather than overwrite. Do not modify
    /// the SOS or relief request or require screening to complete before emergency processing.
    /// Legitimate reanalysis must remain possible; no blanket one-result-per-request restriction applies.
    /// </summary>
    Task CreateWithFlagsAsync(RequestScreeningResult result, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically appends a review and updates review status and final completion timestamp.
    /// Revalidate that the result is PendingReview and compare the expected review-history state
    /// (for example, expected history count and latest review timestamp) before writing; status alone
    /// is insufficient concurrency protection. Prevent conflicting concurrent reviews and preserve
    /// all prior records. Caller must supply server-verified reviewer authorization. RequiresFurtherVerification
    /// leaves status PendingReview and completion timestamp null; DismissFlags and ConfirmConcern
    /// complete review. Reject ordinary reviews of completed results and preserve chronological UTC
    /// timestamps. Never alter underlying SOS or relief request status.
    /// </summary>
    Task AppendReviewAtomicallyAsync(
        Guid screeningResultId,
        RequestScreeningReview review,
        ScreeningReviewStatus resultingReviewStatus,
        DateTime? finalReviewedAtUtc,
        ScreeningReviewStatus expectedReviewStatus,
        int expectedReviewHistoryCount,
        DateTime? expectedLatestReviewAtUtc,
        CancellationToken cancellationToken = default);
}
