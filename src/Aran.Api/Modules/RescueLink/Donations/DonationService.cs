using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>
/// Contains persistence-independent donation rules and mapping. Operations requiring
/// authenticated identity resolution or durable storage fail explicitly until integrated.
/// </summary>
public sealed class DonationService : IDonationService
{
    public Task<DonationResponse> CreateDonationAsync(CreateDonationRequest request, Guid trustedDonorUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Creation requires an authenticated trusted donor identity and persistence.");

    public Task<IReadOnlyList<DonationResponse>> GetMyDonationsAsync(Guid trustedDonorUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Listing donations requires authenticated identity resolution and persistence.");

    public Task<DonationResponse> GetDonationByIdAsync(Guid donationId, Guid trustedCallerUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Retrieval requires persistence and server-side authorization.");

    public Task<DonationResponse> UpdateOrWithdrawDonationAsync(Guid donationId, Guid trustedDonorUserId, UpdateDonationRequest request, CancellationToken cancellationToken = default) =>
        throw Deferred("Updates require persistence and authenticated ownership verification.");

    public Task<IReadOnlyList<DonationResponse>> AdminListDonationsAsync(DonationStatus? status, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Admin listing requires persistence and server-side role authorization.");

    public Task<DonationResponse> AdminReviewDonationAsync(Guid donationId, Guid trustedAdminUserId, ReviewDonationRequest request, CancellationToken cancellationToken = default) =>
        throw Deferred("Review requires persistence and server-side role authorization.");

    /// <summary>Builds a new pending donation after validating the supplied create request.</summary>
    internal static Donation BuildNewDonation(CreateDonationRequest request, Guid donorUserId, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValid(request);
        if (donorUserId == Guid.Empty)
            throw new ArgumentException("A trusted donor user ID is required.", nameof(donorUserId));

        var now = EnsureUtc(utcNow ?? DateTime.UtcNow);
        var donation = new Donation
        {
            Id = Guid.NewGuid(),
            DonorUserId = donorUserId,
            DonorName = request.DonorName,
            DonorPhone = request.DonorPhone,
            DonorEmail = request.DonorEmail,
            CollectionAddress = request.CollectionAddress,
            CollectionLatitude = request.CollectionLatitude,
            CollectionLongitude = request.CollectionLongitude,
            DeliveryMethod = request.DeliveryMethod!.Value,
            Status = DonationStatus.Pending,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        donation.Items = request.Items!.Select(item => new DonationItem
        {
            Id = Guid.NewGuid(),
            DonationId = donation.Id,
            Category = item.Category!.Value,
            Name = item.Name,
            Quantity = item.Quantity,
            UnitOfMeasurement = item.UnitOfMeasurement,
            Description = item.Description
        }).ToList();

        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(),
            DonationId = donation.Id,
            PreviousStatus = null,
            NewStatus = DonationStatus.Pending,
            ActorUserId = donorUserId,
            TimestampUtc = now
        });

        return donation;
    }

    /// <summary>Validates edit/withdraw rules and applies a pending-only request in memory.</summary>
    internal static void ApplyPendingUpdate(Donation donation, UpdateDonationRequest request, Guid trustedDonorUserId, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(donation);
        ArgumentNullException.ThrowIfNull(request);
        EnsureValid(request);
        EnsureTrustedIdentity(trustedDonorUserId);
        EnsureOwner(donation, trustedDonorUserId);
        EnsurePending(donation);
        var now = EnsureUtc(utcNow ?? DateTime.UtcNow);

        if (request.Withdraw == true)
        {
            ChangeStatus(donation, DonationStatus.Withdrawn, trustedDonorUserId, null, now);
            return;
        }

        var donorName = request.DonorName ?? donation.DonorName;
        var donorPhone = request.DonorPhone ?? donation.DonorPhone;
        var donorEmail = request.ClearEmail ? null : request.DonorEmail ?? donation.DonorEmail;
        var collectionAddress = request.CollectionAddress ?? donation.CollectionAddress;
        var collectionLatitude = request.CollectionAddress is not null && !request.CollectionLatitude.HasValue ? null : request.CollectionLatitude ?? donation.CollectionLatitude;
        var collectionLongitude = request.CollectionAddress is not null && !request.CollectionLongitude.HasValue ? null : request.CollectionLongitude ?? donation.CollectionLongitude;
        var deliveryMethod = request.DeliveryMethod ?? donation.DeliveryMethod;
        var items = request.Items?.Select(item => new DonationItem
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, Category = item.Category!.Value,
            Name = item.Name, Quantity = item.Quantity, UnitOfMeasurement = item.UnitOfMeasurement, Description = item.Description
        }).ToList();

        donation.DonorName = donorName;
        donation.DonorPhone = donorPhone;
        donation.DonorEmail = donorEmail;
        donation.CollectionAddress = collectionAddress;
        donation.CollectionLatitude = collectionLatitude;
        donation.CollectionLongitude = collectionLongitude;
        donation.DeliveryMethod = deliveryMethod;
        if (items is not null) donation.Items = items;

        donation.UpdatedAtUtc = now;
    }

    /// <summary>Applies an accepted/rejected pending review, without changing inventory.</summary>
    internal static void ApplyPendingReview(Donation donation, ReviewDonationRequest request, Guid trustedAdminUserId, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(donation);
        ArgumentNullException.ThrowIfNull(request);
        EnsureValid(request);
        EnsureTrustedIdentity(trustedAdminUserId);
        EnsurePending(donation);

        if (request.Status is not DonationStatus.Accepted and not DonationStatus.Rejected)
            throw new ValidationException("Review status must be Accepted or Rejected.");
        if (request.Status == DonationStatus.Rejected && string.IsNullOrWhiteSpace(request.Reason))
            throw new ValidationException("A nonblank reason is required when rejecting a donation.");

        var now = EnsureUtc(utcNow ?? DateTime.UtcNow);
        var normalizedReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        donation.ReviewReason = request.Status == DonationStatus.Rejected ? normalizedReason : null;
        ChangeStatus(donation, request.Status, trustedAdminUserId, normalizedReason, now);
    }

    /// <summary>Maps only fields approved for general donation responses.</summary>
    internal static DonationResponse ToResponse(Donation donation)
    {
        ArgumentNullException.ThrowIfNull(donation);
        return new DonationResponse
        {
            Id = donation.Id,
            Status = donation.Status,
            DeliveryMethod = donation.DeliveryMethod,
            Items = donation.Items.Select(item => new DonationItemResponse
            {
                Id = item.Id,
                Category = item.Category,
                Name = item.Name,
                Quantity = item.Quantity,
                UnitOfMeasurement = item.UnitOfMeasurement,
                Description = item.Description
            }).ToList(),
            StatusHistory = donation.StatusHistory.Select(history => new DonationStatusHistoryResponse
            {
                PreviousStatus = history.PreviousStatus,
                NewStatus = history.NewStatus,
                Reason = null,
                TimestampUtc = history.TimestampUtc
            }).ToList(),
            CreatedAtUtc = donation.CreatedAtUtc,
            UpdatedAtUtc = donation.UpdatedAtUtc
        };
    }

    private static void ChangeStatus(Donation donation, DonationStatus newStatus, Guid actorUserId, string? reason, DateTime utcNow)
    {
        var previousStatus = donation.Status;
        donation.Status = newStatus;
        donation.UpdatedAtUtc = utcNow;
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(),
            DonationId = donation.Id,
            PreviousStatus = previousStatus,
            NewStatus = newStatus,
            ActorUserId = actorUserId,
            Reason = reason,
            TimestampUtc = utcNow
        });
    }

    private static void EnsureValid(object instance)
    {
        var context = new ValidationContext(instance);
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(instance, context, results, validateAllProperties: true))
            throw new ValidationException(string.Join(" ", results.Select(result => result.ErrorMessage)));

        IEnumerable<DonationItemRequest>? nestedItems = instance switch
        {
            CreateDonationRequest create => create.Items,
            UpdateDonationRequest update => update.Items ?? [],
            _ => []
        };

        if (instance is CreateDonationRequest)
        {
            if (nestedItems is null)
                throw new ValidationException("Donation items are required.");

            var creationItems = nestedItems.ToList();
            if (creationItems.Count == 0)
                throw new ValidationException("At least one donation item is required.");

            nestedItems = creationItems;
        }

        var validatedItems = nestedItems ?? Enumerable.Empty<DonationItemRequest>();

        foreach (var item in validatedItems)
        {
            if (item is null)
                throw new ValidationException("Donation items cannot contain null entries.");
            var itemResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(item, new ValidationContext(item), itemResults, validateAllProperties: true))
                throw new ValidationException(string.Join(" ", itemResults.Select(result => result.ErrorMessage)));
        }
    }

    private static void EnsureOwner(Donation donation, Guid trustedDonorUserId)
    {
        if (donation.DonorUserId != trustedDonorUserId)
            throw new UnauthorizedAccessException("The caller does not own this donation.");
    }

    private static void EnsurePending(Donation donation)
    {
        if (donation.Status != DonationStatus.Pending)
            throw new InvalidOperationException("Only pending donations may be edited, withdrawn, or reviewed. This is a provisional business rule.");
    }

    private static void EnsureTrustedIdentity(Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("A trusted caller identity is required.", nameof(userId));
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Timestamp must be UTC.", nameof(value));

    private static InvalidOperationException Deferred(string message) => new(message);
}
