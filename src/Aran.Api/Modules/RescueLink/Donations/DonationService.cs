using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>Donation application service. Repository writes are concurrency guarded and history preserving.</summary>
public sealed class DonationService(
    IDonationRepository repository,
    IHttpContextAccessor httpContextAccessor,
    IAuthorizationService authorization,
    TimeProvider clock) : IDonationService
{
    private const string DonorPolicy = "RescueLinkDonor";
    private const string AdminPolicy = "SharedAdmin";

    public async Task<DonationResponse> CreateDonationAsync(
        CreateDonationRequest request, Guid trustedDonorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireActorAsync(trustedDonorUserId, DonorPolicy, cancellationToken);
        var donation = BuildNewDonation(request, trustedDonorUserId, CurrentUtcTimestamp());
        await repository.CreateAsync(donation, cancellationToken);
        return ToResponse(donation);
    }

    public async Task<IReadOnlyList<DonationResponse>> GetMyDonationsAsync(
        Guid trustedDonorUserId, CancellationToken cancellationToken = default)
    {
        await RequireActorAsync(trustedDonorUserId, DonorPolicy, cancellationToken);
        var donations = await repository.GetByDonorUserIdAsync(trustedDonorUserId, cancellationToken);
        return donations.Select(ToResponse).ToArray();
    }

    public async Task<DonationResponse> GetDonationByIdAsync(
        Guid donationId, Guid trustedCallerUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(donationId, nameof(donationId));
        await RequireAuthenticatedActorAsync(trustedCallerUserId, cancellationToken);
        var donation = await repository.GetByIdAsync(donationId, cancellationToken)
            ?? throw new KeyNotFoundException("The donation was not found.");

        if (donation.DonorUserId == trustedCallerUserId)
        {
            if (!await IsAuthorizedAsync(DonorPolicy))
                await RequireActorAsync(trustedCallerUserId, AdminPolicy, cancellationToken);
        }
        else
        {
            await RequireActorAsync(trustedCallerUserId, AdminPolicy, cancellationToken);
        }

        return ToResponse(donation);
    }

    public async Task<DonationResponse> UpdateOrWithdrawDonationAsync(
        Guid donationId, Guid trustedDonorUserId, UpdateDonationRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureId(donationId, nameof(donationId));
        ArgumentNullException.ThrowIfNull(request);
        await RequireActorAsync(trustedDonorUserId, DonorPolicy, cancellationToken);
        var donation = await repository.GetByIdAsync(donationId, cancellationToken)
            ?? throw new KeyNotFoundException("The donation was not found.");
        if (donation.DonorUserId != trustedDonorUserId)
            throw new UnauthorizedAccessException("The caller is not authorized to update this donation.");

        var expectedStatus = donation.Status;
        var expectedUpdatedAtUtc = ValidateExpectedTimestamp(donation.UpdatedAtUtc);
        ApplyPendingUpdate(donation, request, trustedDonorUserId, NextUtcTimestamp(expectedUpdatedAtUtc));
        await repository.UpdateAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);
        return ToResponse(donation);
    }

    public async Task<IReadOnlyList<DonationResponse>> AdminListDonationsAsync(
        DonationStatus? status, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        await RequireActorAsync(trustedAdminUserId, AdminPolicy, cancellationToken);
        if (status.HasValue && !Enum.IsDefined(status.Value))
            throw new ValidationException("Donation status is undefined.");

        var donations = await repository.GetForAdministrativeReviewAsync(status, cancellationToken);
        return donations.Select(ToResponse).ToArray();
    }

    public async Task<DonationResponse> AdminReviewDonationAsync(
        Guid donationId, Guid trustedAdminUserId, ReviewDonationRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureId(donationId, nameof(donationId));
        ArgumentNullException.ThrowIfNull(request);
        await RequireActorAsync(trustedAdminUserId, AdminPolicy, cancellationToken);
        var donation = await repository.GetByIdAsync(donationId, cancellationToken)
            ?? throw new KeyNotFoundException("The donation was not found.");

        var expectedStatus = donation.Status;
        var expectedUpdatedAtUtc = ValidateExpectedTimestamp(donation.UpdatedAtUtc);
        ApplyPendingReview(donation, request, trustedAdminUserId, NextUtcTimestamp(expectedUpdatedAtUtc));
        await repository.SaveAdministrativeReviewAsync(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);
        return ToResponse(donation);
    }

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
            ReliefRequestId = request.ReliefRequestId,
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
            ReliefRequestId = donation.ReliefRequestId,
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

    private async Task RequireActorAsync(Guid trustedActorId, string policy, CancellationToken cancellationToken)
    {
        await RequireAuthenticatedActorAsync(trustedActorId, cancellationToken);
        if (!await IsAuthorizedAsync(policy))
            throw new UnauthorizedAccessException("The authenticated caller is not authorized for this donation operation.");
    }

    private async Task RequireAuthenticatedActorAsync(Guid trustedActorId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTrustedIdentity(trustedActorId);
        var principal = httpContextAccessor.HttpContext?.User;
        var subjects = principal?.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var subjectId)
            || subjectId == Guid.Empty || subjectId != trustedActorId)
            throw new UnauthorizedAccessException("A matching authenticated caller identity is required.");
    }

    private async Task<bool> IsAuthorizedAsync(string policy)
    {
        var principal = httpContextAccessor.HttpContext?.User;
        return principal is not null && (await authorization.AuthorizeAsync(principal, null, policy)).Succeeded;
    }

    private static void ChangeStatus(Donation donation, DonationStatus newStatus, Guid actorUserId, string? reason, DateTime utcNow)
    {
        var previousStatus = donation.Status;
        donation.Status = newStatus;
        donation.UpdatedAtUtc = utcNow;
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = previousStatus,
            NewStatus = newStatus, ActorUserId = actorUserId, Reason = reason, TimestampUtc = utcNow
        });
    }

    private DateTime CurrentUtcTimestamp() => TruncateToPostgresPrecision(clock.GetUtcNow().UtcDateTime);

    private DateTime NextUtcTimestamp(DateTime expectedUpdatedAtUtc)
    {
        var now = CurrentUtcTimestamp();
        if (now > expectedUpdatedAtUtc) return now;
        if (expectedUpdatedAtUtc.Ticks > DateTime.MaxValue.Ticks - 10)
            throw new ValidationException("Donation timestamp cannot be advanced further.");
        return new DateTime(expectedUpdatedAtUtc.Ticks + 10, DateTimeKind.Utc);
    }

    private static DateTime ValidateExpectedTimestamp(DateTime timestamp)
    {
        if (timestamp.Kind != DateTimeKind.Utc)
            throw new ValidationException("Donation concurrency timestamp must be UTC.");
        if (timestamp.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException("Donation timestamp does not match PostgreSQL microsecond precision.");
        return timestamp;
    }

    private static DateTime TruncateToPostgresPrecision(DateTime timestamp) =>
        new(timestamp.Ticks - timestamp.Ticks % 10, DateTimeKind.Utc);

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

        foreach (var item in nestedItems ?? Enumerable.Empty<DonationItemRequest>())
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

    private static void EnsureId(Guid id, string parameterName)
    {
        if (id == Guid.Empty) throw new ArgumentException("A nonempty identifier is required.", parameterName);
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Timestamp must be UTC.", nameof(value));
}
