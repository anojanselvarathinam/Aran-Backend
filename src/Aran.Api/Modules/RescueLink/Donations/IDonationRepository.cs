namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>
/// Persistence contract for donation aggregates. Implementations must preserve donor ownership
/// constraints, load complete aggregates when required, and preserve historical records.
/// Aggregate changes and their status history must be saved atomically. Updates and reviews
/// must check the expected existing status and concurrency state, prevent conflicting concurrent
/// updates, and report conflicts instead of silently overwriting changes. The concurrency
/// mechanism is intentionally unspecified and must not require a new domain entity property.
/// Authorization remains at the server-side service boundary. Accepting a donation must never
/// increase inventory; only confirmed physical receipt may do so through the inventory workflow.
/// Repository entities are internal domain data and must not be exposed directly to API clients.
/// </summary>
public interface IDonationRepository
{
    /// <summary>Returns a complete donation aggregate, or null when it does not exist.</summary>
    Task<Donation?> GetByIdAsync(Guid donationId, CancellationToken cancellationToken = default);

    /// <summary>Returns donations owned by the specified donor; ownership must be enforced by the implementation.</summary>
    Task<IReadOnlyList<Donation>> GetByDonorUserIdAsync(Guid donorUserId, CancellationToken cancellationToken = default);

    /// <summary>Returns donations for administrative review, optionally filtered by status.</summary>
    Task<IReadOnlyList<Donation>> GetForAdministrativeReviewAsync(DonationStatus? status = null, CancellationToken cancellationToken = default);

    /// <summary>Creates a donation aggregate including its items and initial status history atomically.</summary>
    Task CreateAsync(Donation donation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists validated aggregate edits, optional item replacement and appended status history atomically.
    /// Both expected status and expected UpdatedAtUtc are required: status alone cannot prevent two
    /// concurrent edits that leave the donation Pending from overwriting one another. Implementations
    /// must atomically compare and advance the timestamp and report stale writes as conflicts.
    /// </summary>
    Task UpdateAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists administrative review fields and appended status history atomically, checking both
    /// expected status and expected UpdatedAtUtc. Timestamp comparison prevents stale competing
    /// reviews, including updates with identical status, and conflicts must not overwrite changes.
    /// </summary>
    Task SaveAdministrativeReviewAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default);
}
