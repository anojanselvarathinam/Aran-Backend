using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>
/// EF Core persistence for donation aggregates. Authorization remains the service boundary's
/// responsibility; this repository enforces ownership immutability and aggregate concurrency.
/// Accepting a donation never changes inventory.
/// </summary>
public sealed class DonationRepository(AranDbContext db) : IDonationRepository
{
    public Task<Donation?> GetByIdAsync(Guid donationId, CancellationToken cancellationToken = default)
    {
        if (donationId == Guid.Empty) throw new ArgumentException("A donation ID is required.", nameof(donationId));
        return CompleteAggregate().SingleOrDefaultAsync(donation => donation.Id == donationId, cancellationToken);
    }

    public async Task<IReadOnlyList<Donation>> GetByDonorUserIdAsync(Guid donorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(donorUserId, nameof(donorUserId));
        return await CompleteAggregate().Where(donation => donation.DonorUserId == donorUserId)
            .OrderByDescending(donation => donation.CreatedAtUtc)
            .ThenBy(donation => donation.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Donation>> GetForAdministrativeReviewAsync(
        DonationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value))
            throw new ArgumentOutOfRangeException(nameof(status), "Donation status is undefined.");

        var query = CompleteAggregate();
        if (status.HasValue) query = query.Where(donation => donation.Status == status.Value);
        return await query.OrderByDescending(donation => donation.CreatedAtUtc)
            .ThenBy(donation => donation.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task CreateAsync(Donation donation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(donation);
        ValidateNewAggregate(donation);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Donations.Add(donation);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task UpdateAsync(
        Donation donation,
        DonationStatus expectedStatus,
        DateTime expectedUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        PersistChangeAsync(donation, expectedStatus, expectedUpdatedAtUtc, isAdministrativeReview: false, cancellationToken);

    public Task SaveAdministrativeReviewAsync(
        Donation donation,
        DonationStatus expectedStatus,
        DateTime expectedUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        PersistChangeAsync(donation, expectedStatus, expectedUpdatedAtUtc, isAdministrativeReview: true, cancellationToken);

    private IQueryable<Donation> CompleteAggregate() => db.Donations
        .AsNoTracking()
        .AsSplitQuery()
        .Include(donation => donation.Items.OrderBy(item => item.Id))
        .Include(donation => donation.StatusHistory.OrderBy(history => history.TimestampUtc).ThenBy(history => history.Id));

    private async Task PersistChangeAsync(
        Donation donation,
        DonationStatus expectedStatus,
        DateTime expectedUpdatedAtUtc,
        bool isAdministrativeReview,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(donation);
        ValidateChangeEnvelope(donation, expectedStatus, expectedUpdatedAtUtc, isAdministrativeReview);
        EnsurePostgresTimestampAlignment(expectedUpdatedAtUtc, nameof(expectedUpdatedAtUtc));
        var persistedUpdatedAtUtc = ToPostgresTimestampPrecision(donation.UpdatedAtUtc);
        if (persistedUpdatedAtUtc <= expectedUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("The update timestamp does not advance the expected PostgreSQL microsecond timestamp.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // This conditional timestamp advance acquires the row lock and acts as a compare-and-swap.
        // UpdatedAtUtc is deliberately included with Status: same-status edits must still conflict.
        var affected = await db.Donations
            .Where(current => current.Id == donation.Id && current.Status == expectedStatus
                && current.UpdatedAtUtc == expectedUpdatedAtUtc)
            .ExecuteUpdateAsync(setters => setters.SetProperty(current => current.UpdatedAtUtc, persistedUpdatedAtUtc),
                cancellationToken);
        if (affected != 1)
            throw new DbUpdateConcurrencyException("The donation changed after it was read; reload it before retrying.");

        var currentDonation = await db.Donations
            .Include(current => current.Items)
            .Include(current => current.StatusHistory)
            .SingleOrDefaultAsync(current => current.Id == donation.Id, cancellationToken)
            ?? throw new DbUpdateConcurrencyException("The donation no longer exists.");

        // ExecuteUpdate bypasses EF's change tracker. A donation may still be tracked from a
        // prior CreateAsync in this scope, so the query can resolve to that instance with the
        // old concurrency token. Carry the successful CAS value into both EF values before SaveChanges.
        var updatedAtEntry = db.Entry(currentDonation).Property(current => current.UpdatedAtUtc);
        updatedAtEntry.CurrentValue = persistedUpdatedAtUtc;
        updatedAtEntry.OriginalValue = persistedUpdatedAtUtc;

        if (currentDonation.DonorUserId != donation.DonorUserId || currentDonation.CreatedAtUtc != donation.CreatedAtUtc)
            throw new InvalidOperationException("Donation ownership and creation time cannot be changed.");
        ValidateResultingStatus(donation.Status, expectedStatus, isAdministrativeReview);

        var additions = ValidateHistoryAppend(currentDonation, donation);
        ValidateItems(donation.Items, donation.Id);

        if (isAdministrativeReview)
        {
            currentDonation.Status = donation.Status;
            currentDonation.ReviewReason = donation.ReviewReason;
            currentDonation.UpdatedAtUtc = persistedUpdatedAtUtc;
        }
        else
        {
            CopyMutableFields(donation, currentDonation, persistedUpdatedAtUtc);
            SynchronizeItems(currentDonation, donation.Items);
        }
        foreach (var history in additions)
        {
            db.DonationStatusHistory.Add(new DonationStatusHistory
            {
                Id = history.Id,
                DonationId = currentDonation.Id,
                PreviousStatus = history.PreviousStatus,
                NewStatus = history.NewStatus,
                ActorUserId = history.ActorUserId,
                Reason = history.Reason,
                TimestampUtc = ToPostgresTimestampPrecision(history.TimestampUtc)
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void ValidateNewAggregate(Donation donation)
    {
        EnsureId(donation.Id, nameof(donation.Id));
        EnsureId(donation.DonorUserId, nameof(donation.DonorUserId));
        ValidateUtc(donation.CreatedAtUtc, nameof(donation.CreatedAtUtc));
        ValidateUtc(donation.UpdatedAtUtc, nameof(donation.UpdatedAtUtc));
        if (donation.UpdatedAtUtc < donation.CreatedAtUtc)
            throw new ValidationException("Donation update time cannot precede its creation time.");
        if (donation.Status != DonationStatus.Pending)
            throw new ValidationException("A new donation must begin in Pending status.");
        if (donation.StatusHistory is null || donation.StatusHistory.Count != 1)
            throw new ValidationException("A new donation must include exactly one initial status history record.");
        var initialHistory = donation.StatusHistory.Single();
        ValidateHistory(initialHistory, donation.Id);
        if (initialHistory.ActorUserId != donation.DonorUserId || initialHistory.PreviousStatus.HasValue
            || initialHistory.NewStatus != DonationStatus.Pending)
            throw new ValidationException("Initial donation history must record creation in Pending status.");
        ValidateItems(donation.Items, donation.Id);
    }

    private static void ValidateChangeEnvelope(
        Donation donation,
        DonationStatus expectedStatus,
        DateTime expectedUpdatedAtUtc,
        bool isAdministrativeReview)
    {
        EnsureId(donation.Id, nameof(donation.Id));
        EnsureId(donation.DonorUserId, nameof(donation.DonorUserId));
        if (!Enum.IsDefined(expectedStatus)) throw new ArgumentOutOfRangeException(nameof(expectedStatus));
        ValidateUtc(expectedUpdatedAtUtc, nameof(expectedUpdatedAtUtc));
        ValidateUtc(donation.UpdatedAtUtc, nameof(donation.UpdatedAtUtc));
        ValidateUtc(donation.CreatedAtUtc, nameof(donation.CreatedAtUtc));
        if (donation.UpdatedAtUtc <= expectedUpdatedAtUtc)
            throw new DbUpdateConcurrencyException("The proposed update timestamp must advance the expected concurrency timestamp.");
        if (donation.UpdatedAtUtc < donation.CreatedAtUtc)
            throw new ValidationException("Donation update time cannot precede its creation time.");
        if (expectedStatus != DonationStatus.Pending)
            throw new ValidationException("Donation edits and administrative review require the expected Pending status.");
        if (donation.Items is null || donation.StatusHistory is null)
            throw new ValidationException("Donation items and status history must be supplied as aggregate collections.");
        ValidateItems(donation.Items, donation.Id);
        foreach (var history in donation.StatusHistory)
        {
            if (history is null) throw new ValidationException("Status history cannot contain null records.");
            EnsureId(history.Id, nameof(history.Id));
        }
    }

    private static void ValidateResultingStatus(DonationStatus resultingStatus, DonationStatus expectedStatus, bool isAdministrativeReview)
    {
        if (isAdministrativeReview)
        {
            if (expectedStatus != DonationStatus.Pending || resultingStatus is not DonationStatus.Accepted and not DonationStatus.Rejected)
                throw new ValidationException("Administrative review may only change a Pending donation to Accepted or Rejected.");
        }
        else if (resultingStatus != expectedStatus && !(expectedStatus == DonationStatus.Pending && resultingStatus == DonationStatus.Withdrawn))
        {
            throw new ValidationException("Donation update may only retain Pending status or withdraw a Pending donation.");
        }
    }

    private static List<DonationStatusHistory> ValidateHistoryAppend(Donation current, Donation proposed)
    {
        var currentById = current.StatusHistory.ToDictionary(history => history.Id);
        var additions = new List<DonationStatusHistory>();
        foreach (var proposedHistory in proposed.StatusHistory)
        {
            if (proposedHistory is null) throw new ValidationException("Status history cannot contain null records.");
            if (currentById.ContainsKey(proposedHistory.Id)) continue;
            ValidateHistory(proposedHistory, current.Id);
            additions.Add(proposedHistory);
        }

        var statusChanged = current.Status != proposed.Status;
        if (statusChanged)
        {
            if (additions.Count != 1 || additions[0].PreviousStatus != current.Status
                || additions[0].NewStatus != proposed.Status)
                throw new ValidationException("A donation status change must append its matching status history record.");
        }
        else if (additions.Count != 0)
        {
            throw new ValidationException("A donation edit without a status change cannot append unrelated status history.");
        }

        return additions;
    }

    private static void ValidateItems(ICollection<DonationItem>? items, Guid donationId)
    {
        if (items is null || items.Count == 0)
            throw new ValidationException("A donation must contain at least one item.");
        var ids = new HashSet<Guid>();
        foreach (var item in items)
        {
            if (item is null) throw new ValidationException("Donation items cannot contain null records.");
            EnsureId(item.Id, nameof(item.Id));
            if (!ids.Add(item.Id) || item.DonationId != donationId)
                throw new ValidationException("Donation item IDs must be unique and belong to their donation.");
        }
    }

    private static void ValidateHistory(DonationStatusHistory history, Guid donationId)
    {
        EnsureId(history.Id, nameof(history.Id));
        EnsureId(history.ActorUserId, nameof(history.ActorUserId));
        if (history.DonationId != donationId)
            throw new ValidationException("Donation status history must belong to its donation.");
        ValidateUtc(history.TimestampUtc, nameof(history.TimestampUtc));
        if (!Enum.IsDefined(history.NewStatus) || history.PreviousStatus.HasValue && !Enum.IsDefined(history.PreviousStatus.Value))
            throw new ValidationException("Donation status history contains an undefined status.");
    }

    private static void CopyMutableFields(Donation source, Donation target, DateTime persistedUpdatedAtUtc)
    {
        target.DonorName = source.DonorName;
        target.DonorPhone = source.DonorPhone;
        target.DonorEmail = source.DonorEmail;
        target.CollectionAddress = source.CollectionAddress;
        target.CollectionLatitude = source.CollectionLatitude;
        target.CollectionLongitude = source.CollectionLongitude;
        target.DeliveryMethod = source.DeliveryMethod;
        target.Status = source.Status;
        target.ReviewReason = source.ReviewReason;
        target.UpdatedAtUtc = persistedUpdatedAtUtc;
    }

    private void SynchronizeItems(Donation target, ICollection<DonationItem> proposedItems)
    {
        var proposedById = proposedItems.ToDictionary(item => item.Id);
        foreach (var existing in target.Items.Where(item => !proposedById.ContainsKey(item.Id)).ToList())
            db.DonationItems.Remove(existing);

        var existingById = target.Items.ToDictionary(item => item.Id);
        foreach (var proposed in proposedItems)
        {
            if (existingById.TryGetValue(proposed.Id, out var existing))
            {
                existing.Category = proposed.Category;
                existing.Name = proposed.Name;
                existing.Quantity = proposed.Quantity;
                existing.UnitOfMeasurement = proposed.UnitOfMeasurement;
                existing.Description = proposed.Description;
                continue;
            }

            var added = new DonationItem
            {
                Id = proposed.Id,
                DonationId = target.Id,
                Category = proposed.Category,
                Name = proposed.Name,
                Quantity = proposed.Quantity,
                UnitOfMeasurement = proposed.UnitOfMeasurement,
                Description = proposed.Description
            };
            target.Items.Add(added);
            // With a caller-supplied Guid already set, collection fixup can classify this
            // disconnected replacement as Modified. Explicitly mark it Added so EF inserts it.
            db.DonationItems.Add(added);
        }
    }

    private static void EnsureId(Guid id, string parameterName)
    {
        if (id == Guid.Empty) throw new ArgumentException("A nonempty identifier is required.", parameterName);
    }

    private static void ValidateUtc(DateTime timestamp, string parameterName)
    {
        if (timestamp.Kind != DateTimeKind.Utc)
            throw new ValidationException($"{parameterName} must be UTC.");
    }

    private static void EnsurePostgresTimestampAlignment(DateTime timestamp, string parameterName)
    {
        if (timestamp.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException($"{parameterName} must match PostgreSQL's persisted microsecond precision.");
    }

    // PostgreSQL timestamp with time zone stores microseconds. Truncating to an exactly
    // representable value before the CAS avoids two 100-nanosecond DateTimes collapsing to
    // the same persisted concurrency token.
    private static DateTime ToPostgresTimestampPrecision(DateTime timestamp) =>
        new(timestamp.Ticks - timestamp.Ticks % 10, DateTimeKind.Utc);
}
