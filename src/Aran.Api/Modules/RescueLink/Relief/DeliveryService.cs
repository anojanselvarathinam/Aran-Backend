using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Data;
using Aran.Api.Configuration;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Delivery application service. Unsupported role and receipt paths fail closed.</summary>
public sealed class DeliveryService(
    IDeliveryRepository repository,
    IDonationRepository donations,
    AranDbContext db,
    IHttpContextAccessor httpContextAccessor,
    IAuthorizationService authorization,
    IModuleAudit audit,
    TimeProvider clock,
    IOptions<OtpOptions> otpOptions) : IDeliveryService
{
    private const string AdminPolicy = "SharedAdmin";
    private const string DonorPolicy = "RescueLinkDonor";
    private const string VolunteerPolicy = "RescueLinkVolunteer";

    public async Task<DeliveryResponse> AdminCreateDeliveryAsync(CreateDeliveryRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireActorAsync(trustedAdminUserId, AdminPolicy, cancellationToken);
        ValidateWholeRequest(request);
        if (request.IntendedAssigneeType == DeliveryActorType.Volunteer)
            throw new NotSupportedException("Volunteer assignment is blocked until trusted volunteer eligibility verification is integrated.");
        if (request.IntendedAssigneeType == DeliveryActorType.AuthorizedHubStaff)
            throw new NotSupportedException("Hub staff assignment is blocked until trusted hub-management authorization is integrated.");
        var sources = await BuildSourceSnapshotAsync(request, cancellationToken);
        var delivery = BuildDelivery(request, sources, trustedAdminUserId, CurrentUtcTimestamp());
        await repository.CreateAsync(delivery, cancellationToken);
        audit.Record("RescueLink.Delivery", "delivery_created", trustedAdminUserId.ToString("D"), delivery.Id.ToString("D"));
        return ToResponse(await RequiredDeliveryAsync(delivery.Id, cancellationToken));
    }

    public async Task<IReadOnlyList<DeliveryResponse>> GetMyDeliveriesAsync(Guid trustedActorUserId, CancellationToken cancellationToken = default)
    {
        await RequireAuthenticatedActorAsync(trustedActorUserId, cancellationToken);
        var isDonor = await IsAuthorizedAsync(DonorPolicy);
        var isVolunteer = await IsAuthorizedAsync(VolunteerPolicy);
        if (!isDonor && isVolunteer)
            throw new NotSupportedException("Volunteer delivery listing is unavailable until trusted volunteer eligibility verification is integrated.");
        if (!isDonor)
            throw new UnauthorizedAccessException("Only an authorized donor can list donor-owned deliveries.");

        var rows = await repository.GetByAssignedActorAsync(trustedActorUserId, cancellationToken);
        var authorized = new List<DeliveryResponse>();
        foreach (var delivery in rows)
        {
            // A donor policy (including a dual-role account) only exposes donor assignments
            // backed by the persisted owner relationship; it never grants volunteer access.
            if (delivery.DonationId is not Guid donationId || donationId == Guid.Empty
                || !delivery.Assignments.Any(x => x.AssignedActorUserId == trustedActorUserId
                    && x.ActorType == DeliveryActorType.Donor
                    && x.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted))
                continue;

            var donation = await donations.GetByIdAsync(donationId, cancellationToken);
            if (donation?.Id == donationId && donation.DonorUserId == trustedActorUserId)
                authorized.Add(ToResponse(delivery));
        }
        return authorized;
    }

    public async Task<DeliveryResponse> GetDeliveryByIdAsync(Guid deliveryId, Guid trustedActorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId));
        await RequireAuthenticatedActorAsync(trustedActorUserId, cancellationToken);
        var delivery = await RequiredDeliveryAsync(deliveryId, cancellationToken);
        if (await IsAuthorizedAsync(AdminPolicy)) return ToResponse(delivery);

        var actorAssignments = delivery.Assignments.Where(x => x.AssignedActorUserId == trustedActorUserId
            && x.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted).ToArray();
        if (actorAssignments.Any(x => x.ActorType == DeliveryActorType.Volunteer))
            throw new NotSupportedException("Volunteer delivery access is unavailable until trusted volunteer eligibility verification is integrated.");
        if (actorAssignments.Any(x => x.ActorType == DeliveryActorType.AuthorizedHubStaff))
            throw new NotSupportedException("Hub delivery access is unavailable until trusted hub-management authorization is integrated.");

        var ownsDonation = false;
        if (delivery.DonationId is Guid donationId)
        {
            var donation = await donations.GetByIdAsync(donationId, cancellationToken);
            ownsDonation = donation is not null && donation.Id == donationId && donation.DonorUserId == trustedActorUserId;
        }
        if (!ownsDonation || !await IsAuthorizedAsync(DonorPolicy))
            throw new UnauthorizedAccessException("A persisted donation ownership relationship and donor authorization are required for delivery access.");

        if (actorAssignments.Any(x => x.ActorType != DeliveryActorType.Donor))
            throw new UnauthorizedAccessException("The authenticated actor does not have a supported assignment for this delivery.");
        return ToResponse(delivery);
    }

    public async Task<DeliveryResponse> RespondToAssignmentAsync(Guid deliveryId, DeliveryAcceptanceRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(request);
        await RequireAnyActorPolicyAsync(trustedActorUserId, [DonorPolicy, VolunteerPolicy], cancellationToken);
        Validate(request);
        var delivery = await RequiredDeliveryAsync(deliveryId, cancellationToken);
        var assignment = await repository.GetActiveAssignmentAsync(deliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("An active delivery assignment was not found.");
        await RequireSupportedDonorAssignmentAsync(delivery, assignment, trustedActorUserId, cancellationToken);
        var expectedStatus = delivery.Status;
        var expectedUpdatedAt = ValidateExpectedTimestamp(delivery.UpdatedAtUtc);
        var expectedAssignmentStatus = assignment.Status;
        var expectedAssignedAt = ValidateExpectedTimestamp(assignment.AssignedAtUtc);
        var timestamp = NextUtcTimestamp(expectedUpdatedAt);
        RespondAssignment(delivery, assignment.Id, request,
            new TrustedAssignmentActor(trustedActorUserId, delivery.Id, assignment.Id, RouteEligible: true), timestamp);
        var updatedAssignment = delivery.Assignments.Single(x => x.Id == assignment.Id);
        var history = delivery.StatusHistory.Last();
        await repository.SaveAssignmentResponseAtomicallyAsync(updatedAssignment, expectedAssignmentStatus,
            expectedAssignedAt, history, expectedStatus, expectedUpdatedAt, cancellationToken);
        audit.Record("RescueLink.Delivery", request.Accept == true ? "assignment_accepted" : "assignment_rejected",
            trustedActorUserId.ToString("D"), delivery.Id.ToString("D"));
        return ToResponse(await RequiredDeliveryAsync(deliveryId, cancellationToken));
    }

    public async Task<DeliveryResponse> ConfirmPickupAsync(Guid deliveryId, DeliveryPickupRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(request);
        await RequireAuthenticatedActorAsync(trustedActorUserId, cancellationToken);
        throw new NotSupportedException(
            "Legacy pickup recording is disabled. Use the server-issued pickup credential verification route.");
    }

    public async Task<DeliveryResponse> UpdateDeliveryStatusAsync(Guid deliveryId, UpdateDeliveryStatusRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(request);
        await RequireAnyActorPolicyAsync(trustedActorUserId, [DonorPolicy, VolunteerPolicy], cancellationToken);
        Validate(request);
        var delivery = await RequiredDeliveryAsync(deliveryId, cancellationToken);
        var assignment = await repository.GetActiveAssignmentAsync(deliveryId, cancellationToken)
            ?? throw new InvalidOperationException("Status updates require an accepted assignment.");
        await RequireSupportedDonorAssignmentAsync(delivery, assignment, trustedActorUserId, cancellationToken);
        var expectedStatus = delivery.Status;
        var expectedUpdatedAt = ValidateExpectedTimestamp(delivery.UpdatedAtUtc);
        var timestamp = NextUtcTimestamp(expectedUpdatedAt);
        AdvanceStatus(delivery, request,
            new TrustedDeliveryActor(trustedActorUserId, delivery.Id, Authorized: true), timestamp);
        var history = delivery.StatusHistory.Last();
        await repository.SaveStatusTransitionAtomicallyAsync(delivery.Id, delivery.Status, history.Reason, history,
            expectedStatus, expectedUpdatedAt, cancellationToken);
        audit.Record("RescueLink.Delivery", "delivery_status_advanced", trustedActorUserId.ToString("D"), delivery.Id.ToString("D"));
        return ToResponse(await RequiredDeliveryAsync(deliveryId, cancellationToken));
    }

    public async Task<PickupCredentialResponse> IssuePickupCredentialAsync(Guid deliveryId, Guid trustedDonorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId));
        await RequireActorAsync(trustedDonorUserId, DonorPolicy, cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var delivery = await db.ReliefDeliveries.Include(x => x.Assignments).Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == deliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Delivery was not found.");
        // Volunteer tasks hold a single active (volunteer) assignment; the donor is proven by donation ownership below.
        var assignment = delivery.RouteType == DeliveryRouteType.DonorToRecipient
            ? delivery.Assignments.SingleOrDefault(x =>
                x.Status == DeliveryAssignmentStatus.Accepted && x.ActorType == DeliveryActorType.Volunteer)
                ?? throw new InvalidOperationException("A volunteer must accept this task before a pickup code can be issued.")
            : delivery.Assignments.SingleOrDefault(x =>
                x.Status == DeliveryAssignmentStatus.Accepted
                && x.AssignedActorUserId == trustedDonorUserId
                && x.ActorType == DeliveryActorType.Donor)
                ?? throw new UnauthorizedAccessException("The donor must have an accepted assignment for this delivery.");
        if (delivery.Status != DeliveryStatus.Accepted)
            throw new InvalidOperationException("Pickup credentials require an accepted delivery.");
        if (delivery.DonationId is not Guid donationId)
            throw new UnauthorizedAccessException("Pickup credentials require a source donation.");
        var donation = await donations.GetByIdAsync(donationId, cancellationToken)
            ?? throw new KeyNotFoundException("Source donation was not found.");
        if (donation.DonorUserId != trustedDonorUserId)
            throw new UnauthorizedAccessException("Only the verified source donor may issue pickup credentials.");

        var now = CurrentUtcTimestamp();
        var active = await db.PickupCredentials.Where(x =>
            x.DeliveryId == deliveryId && x.Purpose == "pickup"
            && x.ConsumedAtUtc == null).ToListAsync(cancellationToken);
        if (active.Any(x => now < x.ReissueAvailableAtUtc))
            throw new InvalidOperationException("Pickup credentials cannot be reissued during the cooldown.");
        foreach (var previous in active)
            previous.ConsumedAtUtc = now;

        var qrToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var otp = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var expires = now.AddHours(1); // donor code stays valid for 1 hour
        var credential = new PickupCredential
        {
            DeliveryId = deliveryId,
            DonationId = donationId,
            AssignmentId = assignment.Id,
            IssuedToUserId = trustedDonorUserId,
            Purpose = "pickup",
            IssuedAtUtc = now,
            ExpiresAtUtc = expires,
            ReissueAvailableAtUtc = now.AddSeconds(60),
            QrHash = ComputePickupHash(deliveryId, "qr", qrToken),
            OtpHash = ComputePickupHash(deliveryId, "otp", otp)
        };
        db.PickupCredentials.Add(credential);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        audit.Record("RescueLink.Delivery", "pickup_credentials_issued", trustedDonorUserId.ToString("D"), deliveryId.ToString("D"));
        return new PickupCredentialResponse
        {
            DeliveryId = deliveryId,
            QrPayload = $"RESCUELINK:PICKUP:{deliveryId:D}:{qrToken}",
            Otp = otp,
            ExpiresAtUtc = expires
        };
    }

    public async Task<DeliveryResponse> VerifyPickupCredentialAsync(Guid deliveryId, VerifyPickupCredentialRequest request, Guid trustedVolunteerUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId));
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        ValidateWholeRequest(request.Items is null
            ? new DeliveryPickupRequest { Items = [] }
            : new DeliveryPickupRequest { Items = request.Items });
        await RequireAuthenticatedActorAsync(trustedVolunteerUserId, cancellationToken);
        if (!await IsAuthorizedAsync(VolunteerPolicy))
            throw new UnauthorizedAccessException("An authorized volunteer is required.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var delivery = await db.ReliefDeliveries.Include(x => x.Assignments).Include(x => x.Items).Include(x => x.StatusHistory)
            .SingleOrDefaultAsync(x => x.Id == deliveryId, cancellationToken)
            ?? throw new KeyNotFoundException("Delivery was not found.");
        var assignment = delivery.Assignments.SingleOrDefault(x =>
            x.Status == DeliveryAssignmentStatus.Accepted
            && x.AssignedActorUserId == trustedVolunteerUserId
            && x.ActorType == DeliveryActorType.Volunteer)
            ?? throw new UnauthorizedAccessException("The acting volunteer is not the accepted assigned volunteer.");
        if (delivery.Status != DeliveryStatus.Accepted)
            throw new InvalidOperationException("Pickup is only allowed after assignment acceptance.");

        var credential = await db.PickupCredentials.Where(x =>
            x.DeliveryId == deliveryId && x.Purpose == "pickup"
            && x.AssignmentId == assignment.Id
            && x.ConsumedAtUtc == null)
            .OrderByDescending(x => x.IssuedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("No active pickup credential exists.");
        var now = CurrentUtcTimestamp();
        if (now >= credential.ExpiresAtUtc)
            throw new ValidationException("The pickup credential has expired.");
        if (credential.FailedAttempts >= 5)
            throw new ValidationException("The pickup credential is locked after failed attempts.");

        var credentialType = request.CredentialType.Trim().ToLowerInvariant();
        var credentialValue = request.Credential.Trim();
        var matches = credentialType == "qr"
            ? FixedTimeEqual(ComputePickupHash(deliveryId, "qr", ExtractQrCredentialToken(credentialValue)), credential.QrHash)
            : FixedTimeEqual(ComputePickupHash(deliveryId, "otp", credentialValue), credential.OtpHash);
        if (!matches)
        {
            credential.FailedAttempts++;
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            var attemptsLeft = Math.Max(0, 5 - credential.FailedAttempts);
            throw new ValidationException(attemptsLeft > 0
                ? $"Invalid pickup credential. {attemptsLeft} {(attemptsLeft == 1 ? "try" : "tries")} left."
                : "Invalid pickup credential. The code is now locked; ask the donor for a new code.");
        }

        var entries = request.Items ?? [];
        if (entries.Any(x => x.DeliveryItemId is null || x.PickedUpQuantity <= 0))
            throw new ValidationException("Invalid pickup quantities.");
        foreach (var entry in entries)
        {
            var item = delivery.Items.SingleOrDefault(x => x.Id == entry.DeliveryItemId)
                ?? throw new ValidationException("Unknown delivery item.");
            if (item.PickedUpQuantity != 0 || entry.PickedUpQuantity > item.PlannedQuantity)
                throw new ValidationException("Pickup quantities are invalid or already recorded.");
            item.PickedUpQuantity = entry.PickedUpQuantity;
        }
        if (entries.Count == 0 && delivery.RouteType == DeliveryRouteType.DonorToRecipient)
            foreach (var item in delivery.Items.Where(x => x.PickedUpQuantity == 0))
                item.PickedUpQuantity = item.PlannedQuantity; // "I collected all items"
        credential.ConsumedAtUtc = now;
        credential.FailedAttempts = 0;
        delivery.PickedUpAtUtc = now;
        delivery.Status = DeliveryStatus.PickedUp;
        delivery.UpdatedAtUtc = now;
        // Add through the DbSet: a keyed entity added to a tracked navigation is treated as Modified,
        // which the append-only history guard rejects.
        db.DeliveryStatusHistory.Add(new DeliveryStatusHistory
        {
            Id = Guid.NewGuid(),
            DeliveryId = deliveryId,
            PreviousStatus = DeliveryStatus.Accepted,
            NewStatus = DeliveryStatus.PickedUp,
            ActorUserId = trustedVolunteerUserId,
            TimestampUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        audit.Record("RescueLink.Delivery", "pickup_verified", trustedVolunteerUserId.ToString("D"), deliveryId.ToString("D"));
        return ToResponse(await RequiredDeliveryAsync(deliveryId, cancellationToken));
    }

    private byte[] ComputePickupHash(Guid deliveryId, string credentialType, string credential)
    {
        var keyText = otpOptions.Value.HashingKey;
        var key = DecodeOtpKey(keyText);
        try
        {
            var domain = Encoding.ASCII.GetBytes($"Aran.Pickup.{credentialType}.v1");
            var message = new byte[domain.Length + 16 + Encoding.UTF8.GetByteCount(credential)];
            domain.CopyTo(message, 0);
            deliveryId.TryWriteBytes(message.AsSpan(domain.Length, 16));
            Encoding.UTF8.GetBytes(credential, 0, credential.Length, message, domain.Length + 16);
            return HMACSHA256.HashData(key, message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DecodeOtpKey(string configuredKey)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
            throw new InvalidOperationException("Otp:HashingKey is missing.");
        var key = Convert.FromBase64String(configuredKey);
        if (key.Length < 32)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException("Otp:HashingKey must contain at least 32 bytes.");
        }
        return key;
    }

    private static bool FixedTimeEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        left.Length == 32 && right.Length == 32 && CryptographicOperations.FixedTimeEquals(left, right);

    private static string ExtractQrCredentialToken(string credential)
    {
        const string prefix = "RESCUELINK:PICKUP:";
        if (credential.StartsWith(prefix, StringComparison.Ordinal))
        {
            var separator = credential.LastIndexOf(':');
            if (separator >= 0 && separator + 1 < credential.Length)
                return credential[(separator + 1)..];
        }
        return credential;
    }

    public async Task<DeliveryResponse> ConfirmDeliveryReceiptAsync(Guid deliveryId, ConfirmDeliveryRequest request, Guid trustedReceivingActorUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(deliveryId, nameof(deliveryId)); ArgumentNullException.ThrowIfNull(request);
        await RequireAuthenticatedActorAsync(trustedReceivingActorUserId, cancellationToken);
        ValidateWholeRequest(request);
        cancellationToken.ThrowIfCancellationRequested();
        // No shared record currently proves authority to receive for a hub or shelter, and
        // delivery confirmation is not atomically coupled to stock/transfer settlement.
        throw new NotSupportedException("Receipt confirmation is blocked until trusted destination-receiver authorization and atomic inventory/transfer settlement are integrated.");
    }

    private async Task<DeliverySourceSnapshot> BuildSourceSnapshotAsync(CreateDeliveryRequest request, CancellationToken ct)
    {
        var route = request.RouteType!.Value;
        var snapshot = new DeliverySourceSnapshot();
        if (route is DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter)
        {
            var donation = await donations.GetByIdAsync(request.DonationId!.Value, ct)
                ?? throw new KeyNotFoundException("Donation was not found.");
            snapshot = new DeliverySourceSnapshot
            {
                Donation = donation,
                DonationItems = donation.Items.ToDictionary(x => x.Id, x => new TrustedDeliveryItemSource(
                    x.Name, x.Category, x.UnitOfMeasurement, x.Quantity, donation.Id)),
                VerifiedAssignees = request.IntendedAssigneeType == DeliveryActorType.Donor
                    && request.IntendedAssigneeUserId == donation.DonorUserId
                    ? new HashSet<(Guid, DeliveryActorType, DeliveryRouteType)> { (donation.DonorUserId, DeliveryActorType.Donor, route) }
                    : new HashSet<(Guid, DeliveryActorType, DeliveryRouteType)>()
            };
        }
        else if (route == DeliveryRouteType.HubToHub)
        {
            var transfer = await db.InventoryTransfers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.InventoryTransferId, ct)
                ?? throw new KeyNotFoundException("Inventory transfer was not found.");
            var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transfer.SourceInventoryItemId, ct)
                ?? throw new KeyNotFoundException("Transfer source inventory item was not found.");
            var delivered = await db.ReliefDeliveries.AsNoTracking().Where(x => x.InventoryTransferId == transfer.Id)
                .SelectMany(x => x.Items).SumAsync(x => (decimal?)x.PlannedQuantity, ct) ?? 0m;
            snapshot.Transfer = transfer;
            snapshot.TransferQuantityAlreadyDelivered = delivered;
            snapshot.InventoryItems = new Dictionary<Guid, TrustedDeliveryItemSource>
            {
                [item.Id] = new(item.Name, item.Category, item.UnitOfMeasurement, item.AvailableQuantity, null)
            };
        }
        else
        {
            var reliefRequest = await db.ReliefRequests.AsNoTracking().Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == request.ReliefRequestId, ct)
                ?? throw new KeyNotFoundException("Relief request was not found.");
            if (reliefRequest.Status is not ReliefRequestStatus.Approved and not ReliefRequestStatus.PartiallyFulfilled)
                throw new UnauthorizedAccessException("Delivery requires a persisted approved relief request.");
            var allocations = new Dictionary<Guid, TrustedAllocation>();
            var allocationItems = new Dictionary<Guid, TrustedDeliveryItemSource>();
            foreach (var allocationId in request.Items!.Select(x => x.InventoryAllocationId!.Value).Distinct())
            {
                var allocation = await db.InventoryAllocations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocationId, ct)
                    ?? throw new KeyNotFoundException("Inventory allocation was not found.");
                var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == allocation.InventoryItemId, ct)
                    ?? throw new KeyNotFoundException("Allocated inventory item was not found.");
                var alreadyPlanned = await db.DeliveryItems.Where(x => x.InventoryAllocationId == allocationId)
                    .SumAsync(x => (decimal?)x.PlannedQuantity, ct) ?? 0m;
                allocations.Add(allocationId, new(allocation.InventoryItemId, item.ReliefHubId,
                    allocation.ReliefRequestId, allocation.Status, allocation.AllocatedQuantity - alreadyPlanned));
                allocationItems.Add(allocationId, new(item.Name, item.Category, item.UnitOfMeasurement,
                    allocation.AllocatedQuantity - alreadyPlanned));
            }
            snapshot.Allocations = allocations;
            snapshot.AllocationItems = allocationItems;
            snapshot.ApprovedAllocationIds = allocations.Where(x => x.Value.ReliefRequestId == reliefRequest.Id
                    && x.Value.Status == InventoryAllocationStatus.Allocated).Select(x => x.Key).ToHashSet();
        }

        var hubIds = new[] { request.SourceReliefHubId, request.DestinationReliefHubId }.Where(x => x.HasValue)
            .Select(x => x!.Value).Distinct().ToArray();
        var hubs = await db.ReliefHubs.AsNoTracking().Where(x => hubIds.Contains(x.Id)).ToListAsync(ct);
        snapshot.VerifiedHubs = hubs.Select(x => new TrustedHubVerification(x.Id, x.IsActive)).ToArray();
        if (request.DestinationShelterId is Guid shelterId)
        {
            var shelter = await db.Shelters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == shelterId, ct)
                ?? throw new KeyNotFoundException("Destination shelter was not found.");
            snapshot.VerifiedShelters = [new TrustedShelterVerification(shelter.Id, shelter.IsVerified)];
        }
        return snapshot;
    }

    private async Task RequireSupportedDonorAssignmentAsync(ReliefDelivery delivery, DeliveryAssignment assignment,
        Guid actorId, CancellationToken ct)
    {
        if (assignment.AssignedActorUserId != actorId)
            throw new UnauthorizedAccessException("Only the assigned actor may perform this delivery action.");
        if (assignment.ActorType != DeliveryActorType.Donor
            || delivery.RouteType is not (DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter))
            throw new NotSupportedException("Volunteer and hub-staff delivery actions are blocked until trusted eligibility and hub-management providers are available.");
        if (delivery.DonationId is not Guid donationId || donationId == Guid.Empty)
            throw new UnauthorizedAccessException("Donor delivery actions require a valid source donation.");
        var donation = await donations.GetByIdAsync(donationId, ct)
            ?? throw new KeyNotFoundException("Source donation was not found.");
        if (donation.Id != delivery.DonationId || donation.DonorUserId != actorId)
            throw new UnauthorizedAccessException("Only the verified donor who owns the source donation may act on this assignment.");
    }

    private async Task<ReliefDelivery> RequiredDeliveryAsync(Guid id, CancellationToken ct) =>
        await repository.GetByIdAsync(id, ct) ?? throw new KeyNotFoundException("Delivery was not found.");

    private async Task RequireActorAsync(Guid trustedActorId, string policy, CancellationToken ct)
    {
        await RequireAuthenticatedActorAsync(trustedActorId, ct);
        if (!await IsAuthorizedAsync(policy)) throw new UnauthorizedAccessException("Authenticated actor is not authorized for this delivery operation.");
    }

    private async Task RequireAnyActorPolicyAsync(Guid actorId, IReadOnlyList<string> policies, CancellationToken ct)
    {
        await RequireAuthenticatedActorAsync(actorId, ct);
        foreach (var policy in policies) if (await IsAuthorizedAsync(policy)) return;
        throw new UnauthorizedAccessException("Authenticated actor is not authorized to list RescueLink deliveries.");
    }

    private async Task RequireAuthenticatedActorAsync(Guid actorId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actorId == Guid.Empty) throw new UnauthorizedAccessException("A trusted actor identity is required.");
        var principal = httpContextAccessor.HttpContext?.User;
        var subjects = principal?.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var sub)
            || sub == Guid.Empty || sub != actorId)
            throw new UnauthorizedAccessException("A matching authenticated sub claim is required.");
    }

    private async Task<bool> IsAuthorizedAsync(string policy)
    {
        var principal = httpContextAccessor.HttpContext?.User;
        return principal is not null && (await authorization.AuthorizeAsync(principal, null, policy)).Succeeded;
    }

    private DateTime CurrentUtcTimestamp() => TruncateToPostgresPrecision(clock.GetUtcNow().UtcDateTime);
    private DateTime NextUtcTimestamp(DateTime expected)
    {
        expected = ValidateExpectedTimestamp(expected);
        var now = CurrentUtcTimestamp();
        if (now > expected) return now;
        if (expected.Ticks > DateTime.MaxValue.Ticks - 10) throw new ValidationException("Delivery timestamp cannot be advanced further.");
        return new DateTime(expected.Ticks + 10, DateTimeKind.Utc);
    }

    private static DateTime ValidateExpectedTimestamp(DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc) throw new ValidationException("Delivery concurrency timestamp must be UTC.");
        if (value.Ticks % 10 != 0) throw new DbUpdateConcurrencyException("Delivery timestamp does not match PostgreSQL microsecond precision.");
        return value;
    }

    private static DateTime TruncateToPostgresPrecision(DateTime value) =>
        new(value.Ticks - value.Ticks % 10, DateTimeKind.Utc);

    private static void EnsureId(Guid id, string name) { if (id == Guid.Empty) throw new ArgumentException("A nonempty identifier is required.", name); }
    private static NotSupportedException Deferred(string message) => new(message);

    private static void ValidateWholeRequest<T>(T request) where T : class
    {
        Validate(request);
        if (request is CreateDeliveryRequest create)
            ValidateNested(create.Items, nameof(create.Items));
        if (request is DeliveryPickupRequest pickup)
            ValidateNested(pickup.Items, nameof(pickup.Items));
        if (request is ConfirmDeliveryRequest confirm)
            ValidateNested(confirm.Items, nameof(confirm.Items));
    }

    private static void ValidateNestedRequest(CreateDeliveryRequest request) => ValidateWholeRequest(request);

    internal static ReliefDelivery BuildDelivery(CreateDeliveryRequest request, DeliverySourceSnapshot sources, Guid trustedCreatorId, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sources);
        Validate(request);
        EnsureActor(trustedCreatorId);
        var now = Utc(utcNow);
        ValidateNested(request.Items, nameof(request.Items));
        var items = ResolveItems(request, sources);
        VerifyRoute(request, sources, items);
        VerifyAssignee(request, sources);
        var delivery = new ReliefDelivery
        {
            Id = Guid.NewGuid(), RouteType = request.RouteType!.Value, DonationId = request.DonationId,
            InventoryTransferId = request.InventoryTransferId, ReliefRequestId = request.ReliefRequestId,
            SourceReliefHubId = request.SourceReliefHubId, DestinationReliefHubId = request.DestinationReliefHubId,
            DestinationShelterId = request.DestinationShelterId, Status = DeliveryStatus.PendingAssignment,
            CreatedByActorUserId = trustedCreatorId, CreatedAtUtc = now, UpdatedAtUtc = now,
            Items = items.Select(item => { item.DeliveryId = Guid.Empty; return item; }).ToList()
        };
        delivery.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, NewStatus = DeliveryStatus.PendingAssignment, ActorUserId = trustedCreatorId, TimestampUtc = now });
        foreach (var item in delivery.Items) item.DeliveryId = delivery.Id;
        if (request.IntendedAssigneeUserId.HasValue)
        {
            delivery.Status = DeliveryStatus.Assigned;
            delivery.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, PreviousStatus = DeliveryStatus.PendingAssignment, NewStatus = DeliveryStatus.Assigned, ActorUserId = trustedCreatorId, TimestampUtc = now });
        }
        if (request.IntendedAssigneeUserId.HasValue)
            delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = request.IntendedAssigneeUserId.Value, ActorType = request.IntendedAssigneeType!.Value, AssignedByUserId = trustedCreatorId, Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = now });
        return delivery;
    }

    internal static void RespondAssignment(ReliefDelivery delivery, Guid assignmentId, DeliveryAcceptanceRequest request, TrustedAssignmentActor verification, DateTime? utcNow = null)
    {
        Validate(request); var now = Utc(utcNow); var actorId = verification.ActorId;
        EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || verification.AssignmentId != assignmentId || !verification.RouteEligible) throw new UnauthorizedAccessException("Trusted assignment verification does not match delivery, actor, and route.");
        if (delivery.Status != DeliveryStatus.Assigned) throw new InvalidOperationException("Assignment may only be answered while the delivery is Assigned.");
        var assignment = delivery.Assignments.SingleOrDefault(a => a.Id == assignmentId && a.AssignedActorUserId == actorId) ?? throw new UnauthorizedAccessException("Only the assigned actor may respond.");
        if (assignment.DeliveryId != delivery.Id) throw new UnauthorizedAccessException("Assignment is not part of this delivery.");
        if (assignment.Status != DeliveryAssignmentStatus.Pending) throw new InvalidOperationException("Assignment is no longer pending.");
        assignment.Status = request.Accept!.Value ? DeliveryAssignmentStatus.Accepted : DeliveryAssignmentStatus.Rejected;
        assignment.RejectionReason = request.Accept.Value ? null : request.RejectionReason!.Trim(); assignment.RespondedAtUtc = now;
        if (request.Accept.Value) ChangeStatus(delivery, DeliveryStatus.Accepted, actorId, null, now);
        else ChangeStatus(delivery, DeliveryStatus.PendingAssignment, actorId, assignment.RejectionReason, now);
    }

    internal static void ConfirmPickup(ReliefDelivery delivery, DeliveryPickupRequest request, TrustedAssignmentActor verification, DateTime? utcNow = null)
    {
        Validate(request); ValidateNested(request.Items, nameof(request.Items)); var now = Utc(utcNow); var actorId = verification.ActorId;
        EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || !verification.RouteEligible || !delivery.Assignments.Any(a => a.Id == verification.AssignmentId && a.AssignedActorUserId == actorId && a.Status == DeliveryAssignmentStatus.Accepted)) throw new UnauthorizedAccessException("An accepted verified assignment for this delivery is required.");
        if (!delivery.Assignments.Any(a => a.Id == verification.AssignmentId && a.DeliveryId == delivery.Id)) throw new UnauthorizedAccessException("Accepted assignment does not belong to this delivery.");
        if (delivery.Status != DeliveryStatus.Accepted) throw new InvalidOperationException("Pickup is only allowed after assignment acceptance.");
        if (delivery.PickedUpAtUtc.HasValue || delivery.Items.Any(i => i.PickedUpQuantity != 0)) throw new InvalidOperationException("Pickup has already been recorded.");
        if (delivery.Items.Any(i => i.ConfirmedReceivedQuantity != 0)) throw new InvalidOperationException("Pickup cannot proceed when received quantities have already been recorded.");
        var entries = request.Items!;
        if (entries.Select(i => i.DeliveryItemId).Distinct().Count() != entries.Count) throw new ValidationException("Duplicate pickup item.");
        var updates = entries.Select(entry => (Item: delivery.Items.SingleOrDefault(i => i.Id == entry.DeliveryItemId) ?? throw new ValidationException("Unknown delivery item."), Qty: entry.PickedUpQuantity)).ToList();
        if (delivery.Items.Any(i => i.DeliveryId != delivery.Id || i.PlannedQuantity <= 0 || i.PickedUpQuantity < 0 || i.ConfirmedReceivedQuantity < 0) || updates.Any(x => x.Qty > x.Item.PlannedQuantity)) throw new ValidationException("Invalid delivery item relationship or quantity.");
        foreach (var update in updates) update.Item.PickedUpQuantity = update.Qty;
        delivery.PickedUpAtUtc = now; ChangeStatus(delivery, DeliveryStatus.PickedUp, actorId, null, now);
    }

    internal static void AdvanceStatus(ReliefDelivery delivery, UpdateDeliveryStatusRequest request, TrustedDeliveryActor verification, DateTime? utcNow = null)
    {
        Validate(request); var now = Utc(utcNow); var actorId = verification.ActorId; EnsureActor(actorId);
        if (verification.DeliveryId != delivery.Id || !verification.Authorized) throw new UnauthorizedAccessException("Actor is not authorized for this delivery.");
        if (delivery.Status is DeliveryStatus.Delivered or DeliveryStatus.PartiallyDelivered or DeliveryStatus.Cancelled)
            throw new InvalidOperationException("Terminal deliveries cannot return to active states.");
        var expected = delivery.Status switch { DeliveryStatus.PickedUp => DeliveryStatus.InTransit, DeliveryStatus.InTransit => DeliveryStatus.AwaitingConfirmation, _ => (DeliveryStatus?)null };
        if (!expected.HasValue || expected.Value != request.Status) throw new InvalidOperationException("Requested status transition is not allowed.");
        ChangeStatus(delivery, expected.Value, actorId, Normalize(request.Reason), now);
    }

    internal static DeliveryConfirmationPlan PlanConfirmation(ReliefDelivery delivery, ConfirmDeliveryRequest request, TrustedReceivingActor verification, IEnumerable<DeliveryConfirmation> knownConfirmations, DateTime? utcNow = null)
    {
        Validate(request); ValidateNested(request.Items, nameof(request.Items)); var now = Utc(utcNow); var receivingActorId = verification.ActorId; EnsureActor(receivingActorId);
        if (delivery.Status != DeliveryStatus.AwaitingConfirmation) throw new InvalidOperationException("Delivery is not awaiting confirmation.");
        var expectedDestination = delivery.RouteType switch
        {
            DeliveryRouteType.DonorToHub or DeliveryRouteType.HubToHub => (Id: delivery.DestinationReliefHubId, Type: DeliveryDestinationType.ReliefHub),
            DeliveryRouteType.DonorToShelter or DeliveryRouteType.HubToShelter => (Id: delivery.DestinationShelterId, Type: DeliveryDestinationType.Shelter),
            _ => (Id: (Guid?)null, Type: (DeliveryDestinationType?)null)
        };
        if (!expectedDestination.Id.HasValue || !expectedDestination.Type.HasValue || verification.DeliveryId != delivery.Id || !verification.DestinationVerified || verification.DestinationId != expectedDestination.Id.Value || verification.DestinationType != expectedDestination.Type.Value)
            throw new UnauthorizedAccessException("Receiving actor is not verified for the exact destination ID and type.");
        var normalizedReference = OperationReferenceNormalizer.Normalize(request.ConfirmationOperationReference);
        var known = knownConfirmations.ToList();
        foreach (var prior in delivery.Confirmations.Concat(known))
        {
            NormalizedOperationReference priorReference;
            try
            {
                priorReference = OperationReferenceNormalizer.NormalizeHistorical(prior.ConfirmationOperationReference);
            }
            catch (ValidationException exception)
            {
                throw new InvalidOperationException("A persisted confirmation has an invalid operation reference.", exception);
            }

            if (prior.DeliveryId == delivery.Id && OperationReferenceNormalizer.KeysEqual(priorReference.CanonicalKey, normalizedReference.CanonicalKey))
                throw new InvalidOperationException("Confirmation reference already exists.");
        }
        if (delivery.Confirmations.Any(c => c.DeliveryId == delivery.Id) || known.Any(c => c.DeliveryId == delivery.Id)) throw new InvalidOperationException("Ordinary final confirmation has already been recorded; discrepancy resolution is deferred.");
        var entries = request.Items!;
        var byId = entries.ToDictionary(i => i.DeliveryItemId!.Value);
        if (delivery.Items.Count == 0 || !delivery.Items.Any(item => item.PickedUpQuantity > 0)) throw new ValidationException("At least one picked-up item is required for confirmation.");
        if (delivery.Items.Any(item => item.PickedUpQuantity > 0 && !byId.ContainsKey(item.Id)) || entries.Any(e => !delivery.Items.Any(i => i.Id == e.DeliveryItemId && i.PickedUpQuantity > 0))) throw new ValidationException("Confirmation must account for every picked-up item and no unpicked or unrelated items.");
        if (delivery.Items.Any(i => i.DeliveryId != delivery.Id || i.PlannedQuantity <= 0 || i.PickedUpQuantity < 0 || i.ConfirmedReceivedQuantity != 0 || i.PickedUpQuantity > i.PlannedQuantity)) throw new ValidationException("Ordinary first confirmation requires consistent items with zero existing received quantities.");
        if (known.Any(c => c.DeliveryId != delivery.Id || c.ConfirmedReceivedQuantity < 0 || c.MissingQuantity < 0 || !delivery.Items.Any(i => i.Id == c.DeliveryItemId && i.DeliveryId == c.DeliveryId) || c.ConfirmedReceivedQuantity + c.MissingQuantity != delivery.Items.Single(i => i.Id == c.DeliveryItemId).PickedUpQuantity)) throw new ValidationException("Prior confirmation records are invalid or inconsistent.");
        var plans = delivery.Items.Where(i => i.PickedUpQuantity > 0).Select(item =>
        {
            var quantity = byId[item.Id].ConfirmedReceivedQuantity!.Value;
            if (quantity > item.PickedUpQuantity) throw new ValidationException("Received quantity exceeds picked-up quantity.");
            return new DeliveryConfirmation { Id = Guid.NewGuid(), DeliveryId = delivery.Id, DeliveryItemId = item.Id, ConfirmedReceivedQuantity = quantity, MissingQuantity = item.PickedUpQuantity - quantity, ConfirmingActorUserId = receivingActorId, ConfirmationOperationReference = normalizedReference.Value, ConfirmationOperationReferenceKey = normalizedReference.CanonicalKey.ToArray(), DiscrepancyNotes = string.IsNullOrWhiteSpace(request.DiscrepancyNotes) ? null : request.DiscrepancyNotes.Trim(), ConfirmedAtUtc = now };
        }).ToList();
        var totals = delivery.Items.ToDictionary(i => i.Id, i => checked(i.ConfirmedReceivedQuantity + plans.Where(p => p.DeliveryItemId == i.Id).Sum(p => p.ConfirmedReceivedQuantity)));
        var anyReceived = plans.Any(p => p.ConfirmedReceivedQuantity > 0);
        var allPlannedReceived = delivery.Items.All(i => totals[i.Id] == i.PlannedQuantity);
        var nextStatus = !anyReceived ? DeliveryStatus.AwaitingConfirmation : allPlannedReceived ? DeliveryStatus.Delivered : DeliveryStatus.PartiallyDelivered;
        var history = new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = delivery.Id, PreviousStatus = delivery.Status, NewStatus = nextStatus, ActorUserId = receivingActorId, Reason = Normalize(request.DiscrepancyNotes), TimestampUtc = now };
        return new DeliveryConfirmationPlan(
    plans, totals, nextStatus, history,
    nextStatus is DeliveryStatus.Delivered
        or DeliveryStatus.PartiallyDelivered
        ? now : null);
         }

    internal static DeliveryResponse ToResponse(ReliefDelivery delivery) => new()
    {
        Id = delivery.Id, RouteType = delivery.RouteType, DonationId = delivery.DonationId, InventoryTransferId = delivery.InventoryTransferId,
        ReliefRequestId = delivery.ReliefRequestId, SourceReliefHubId = delivery.SourceReliefHubId, DestinationReliefHubId = delivery.DestinationReliefHubId,
        DestinationShelterId = delivery.DestinationShelterId, Status = delivery.Status, CreatedAtUtc = delivery.CreatedAtUtc, UpdatedAtUtc = delivery.UpdatedAtUtc,
        PickedUpAtUtc = delivery.PickedUpAtUtc, CompletedAtUtc = delivery.CompletedAtUtc,
        Items = delivery.Items.Select(i => new DeliveryItemResponse { Id = i.Id, DonationItemId = i.DonationItemId, InventoryItemId = i.InventoryItemId, InventoryAllocationId = i.InventoryAllocationId, Name = i.Name, Category = i.Category, UnitOfMeasurement = i.UnitOfMeasurement, PlannedQuantity = i.PlannedQuantity, PickedUpQuantity = i.PickedUpQuantity, ConfirmedReceivedQuantity = i.ConfirmedReceivedQuantity }).ToList(),
        Assignments = delivery.Assignments.Select(a => new DeliveryAssignmentResponse { Id = a.Id, ActorType = a.ActorType, Status = a.Status, AssignedAtUtc = a.AssignedAtUtc, RespondedAtUtc = a.RespondedAtUtc }).ToList(),
        StatusHistory = delivery.StatusHistory.Select(h => new DeliveryStatusHistoryResponse { PreviousStatus = h.PreviousStatus, NewStatus = h.NewStatus, TimestampUtc = h.TimestampUtc }).ToList(),
        Confirmations = delivery.Confirmations.Select(c => new DeliveryConfirmationResponse { Id = c.Id, DeliveryItemId = c.DeliveryItemId, ConfirmedReceivedQuantity = c.ConfirmedReceivedQuantity, MissingQuantity = c.MissingQuantity, ConfirmedAtUtc = c.ConfirmedAtUtc }).ToList()
    };

    private static List<DeliveryItem> ResolveItems(CreateDeliveryRequest request, DeliverySourceSnapshot sources) => request.Items!.Select(input =>
    {
        var source = sources.Resolve(input) ?? throw new ValidationException("Delivery item source was not found in its route-specific trusted records.");
        if (input.PlannedQuantity > source.RemainingQuantity) throw new ValidationException("Planned quantity exceeds trusted remaining source quantity.");
        return new DeliveryItem { Id = Guid.NewGuid(), DonationItemId = input.DonationItemId, InventoryItemId = input.InventoryItemId, InventoryAllocationId = input.InventoryAllocationId, Name = source.Name, Category = source.Category, UnitOfMeasurement = source.Unit, PlannedQuantity = input.PlannedQuantity };
    }).ToList();

    private static void VerifyRoute(CreateDeliveryRequest r, DeliverySourceSnapshot s, List<DeliveryItem> items)
    {
        if (r.RouteType == DeliveryRouteType.DonorToHub || r.RouteType == DeliveryRouteType.DonorToShelter)
        {
            if (r.DonationId is not Guid donationId || donationId == Guid.Empty || s.Donation is null || s.Donation.Id != donationId || s.Donation.Status != DonationStatus.Accepted)
                throw new ValidationException("A nonempty matching accepted donation is required.");
        }
        if (r.RouteType == DeliveryRouteType.HubToHub)
        {
            var transfer = s.Transfer;
            if (items.Count != 1 || items[0].InventoryItemId is not Guid sourceItemId || transfer is null || transfer.Id != r.InventoryTransferId || transfer.Status != InventoryTransferStatus.Pending || transfer.SourceReliefHubId != r.SourceReliefHubId || transfer.DestinationReliefHubId != r.DestinationReliefHubId || transfer.SourceInventoryItemId != sourceItemId || transfer.TransferQuantity <= 0 || s.TransferQuantityAlreadyDelivered < 0 || s.TransferQuantityAlreadyDelivered > transfer.TransferQuantity || items[0].PlannedQuantity > transfer.TransferQuantity - s.TransferQuantityAlreadyDelivered)
                throw new ValidationException("A matching pending transfer with sufficient remaining quantity and verified hubs/item is required.");
        }
        if (r.RouteType == DeliveryRouteType.HubToShelter && items.Any(i => !s.Allocations.TryGetValue(i.InventoryAllocationId!.Value, out var a) || a.Status != InventoryAllocationStatus.Allocated || a.InventoryItemId != i.InventoryItemId || a.ReliefRequestId != r.ReliefRequestId || a.SourceReliefHubId != r.SourceReliefHubId || i.PlannedQuantity > a.RemainingQuantity)) throw new ValidationException("Matching approved allocation records are required.");
        if (items.Any(i => (r.RouteType is DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter) && (!s.DonationItems.TryGetValue(i.DonationItemId!.Value, out var source) || source.DonationId != r.DonationId))) throw new ValidationException("Donation items must belong to the specified donation.");
        if (r.RouteType is DeliveryRouteType.HubToHub or DeliveryRouteType.HubToShelter && !s.VerifiedHubs.Any(h => h.HubId == r.SourceReliefHubId && h.IsEligible)) throw new ValidationException("Source hub is not verified active.");
        if (r.DestinationReliefHubId is Guid destinationHubId && !s.VerifiedHubs.Any(h => h.HubId == destinationHubId && h.IsEligible)) throw new ValidationException("Destination hub is not verified active.");
        if (r.DestinationShelterId is Guid shelterId && !s.VerifiedShelters.Any(shelter => shelter.ShelterId == shelterId && shelter.IsEligible)) throw new ValidationException("Destination shelter is not verified eligible.");
    }

    internal static void Assign(ReliefDelivery delivery, Guid actorId, DeliveryActorType actorType, Guid assignedBy, TrustedAssignee verification, DateTime? utcNow = null)
    {
        var now = Utc(utcNow); EnsureActor(actorId); EnsureActor(assignedBy);
        if (delivery.Status != DeliveryStatus.PendingAssignment) throw new InvalidOperationException("Assignment is allowed only while PendingAssignment.");
        if (verification.ActorId != actorId || verification.DeliveryId != delivery.Id || verification.ActorType != actorType || !verification.RouteEligible) throw new UnauthorizedAccessException("Assignee is not verified for this delivery route.");
        var allowedType = delivery.RouteType switch
        {
            DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter => actorType is DeliveryActorType.Donor or DeliveryActorType.Volunteer,
            DeliveryRouteType.HubToHub => actorType == DeliveryActorType.AuthorizedHubStaff,
            DeliveryRouteType.HubToShelter => actorType == DeliveryActorType.Volunteer,
            _ => false
        };
        if (!allowedType) throw new UnauthorizedAccessException("Actor type is not permitted for this route.");
        if (actorType == DeliveryActorType.Donor &&
            (delivery.DonationId is not Guid deliveryDonationId || deliveryDonationId == Guid.Empty ||
             verification.DonationId is not Guid verifiedDonationId || verifiedDonationId == Guid.Empty ||
             verification.DonationOwnerId is not Guid verifiedOwnerId || verifiedOwnerId == Guid.Empty ||
             verifiedDonationId != deliveryDonationId || verifiedOwnerId != actorId))
            throw new UnauthorizedAccessException("Donor reassignment requires verified ownership of this delivery's donation.");
        if (delivery.Assignments.Any(a => a.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted)) throw new InvalidOperationException("An active assignment already exists.");
        delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = actorId, ActorType = actorType, AssignedByUserId = assignedBy, Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = now });
        ChangeStatus(delivery, DeliveryStatus.Assigned, assignedBy, null, now);
    }

    private static void ChangeStatus(ReliefDelivery d, DeliveryStatus status, Guid actor, string? reason, DateTime now) { var prior = d.Status; d.Status = status; d.UpdatedAtUtc = now; d.StatusHistory.Add(new DeliveryStatusHistory { Id = Guid.NewGuid(), DeliveryId = d.Id, PreviousStatus = prior, NewStatus = status, ActorUserId = actor, Reason = reason, TimestampUtc = now }); }
    private static void Validate(object value) { var errors = new List<ValidationResult>(); if (!Validator.TryValidateObject(value, new ValidationContext(value), errors, true)) throw new ValidationException(string.Join(" ", errors.Select(e => e.ErrorMessage))); }
    private static void ValidateNested<T>(IEnumerable<T>? items, string member) where T : class { if (items is null) throw new ValidationException($"{member} is required."); foreach (var item in items) { if (item is null) throw new ValidationException($"{member} cannot contain null entries."); Validate(item); } }
    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static void VerifyAssignee(CreateDeliveryRequest request, DeliverySourceSnapshot sources)
    {
        if (!request.IntendedAssigneeUserId.HasValue) return;
        var actorId = request.IntendedAssigneeUserId.Value;
        var type = request.IntendedAssigneeType!.Value;
        if (type == DeliveryActorType.Donor && (request.DonationId is not Guid donationId || sources.Donation?.Id != donationId || sources.Donation.DonorUserId != actorId))
            throw new UnauthorizedAccessException("Donor assignee must own the donation.");
        if (!sources.VerifiedAssignees.Contains((actorId, type, request.RouteType!.Value)))
            throw new UnauthorizedAccessException("Intended assignee is not verified for this route.");
    }
    private static DateTime Utc(DateTime? t) { var value = t ?? DateTime.UtcNow; return value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Timestamp must be UTC."); }
    private static void EnsureActor(Guid id) { if (id == Guid.Empty) throw new ArgumentException("Trusted actor ID required."); }
}

internal sealed record TrustedDeliveryItemSource(
    string Name,
    DonationCategory Category,
    string Unit,
    decimal RemainingQuantity,
    Guid? DonationId = null);
internal sealed record TrustedHubVerification(Guid HubId, bool IsEligible);
internal sealed record TrustedShelterVerification(Guid ShelterId, bool IsEligible);
internal sealed record TrustedAllocation(Guid InventoryItemId, Guid SourceReliefHubId, Guid ReliefRequestId, InventoryAllocationStatus Status, decimal RemainingQuantity);
internal sealed record TrustedAssignmentActor(Guid ActorId, Guid DeliveryId, Guid AssignmentId, bool RouteEligible);
internal sealed record TrustedDeliveryActor(Guid ActorId, Guid DeliveryId, bool Authorized);
internal sealed record TrustedReceivingActor(Guid ActorId, Guid DeliveryId, Guid DestinationId, DeliveryDestinationType DestinationType, bool DestinationVerified);
internal enum DeliveryDestinationType { ReliefHub, Shelter }
internal sealed record TrustedAssignee(Guid ActorId, Guid DeliveryId, DeliveryActorType ActorType, bool RouteEligible, Guid? DonationId = null, Guid? DonationOwnerId = null);
internal sealed record DeliveryConfirmationPlan(
    IReadOnlyList<DeliveryConfirmation> Confirmations,
    IReadOnlyDictionary<Guid, decimal> ResultingReceivedQuantities,
    DeliveryStatus ResultingStatus,
    DeliveryStatusHistory? StatusHistory,
    DateTime? CompletedAtUtc);
    internal sealed class DeliverySourceSnapshot
{
    public Donation? Donation { get; set; }
    public InventoryTransfer? Transfer { get; set; }
    public decimal TransferQuantityAlreadyDelivered { get; set; }
    public IReadOnlyList<TrustedHubVerification> VerifiedHubs { get; set; } = [];
    public IReadOnlyList<TrustedShelterVerification> VerifiedShelters { get; set; } = [];
    public IReadOnlySet<(Guid, DeliveryActorType, DeliveryRouteType)> VerifiedAssignees { get; set; } = new HashSet<(Guid, DeliveryActorType, DeliveryRouteType)>();
    public IReadOnlyDictionary<Guid, TrustedAllocation> Allocations { get; set; } = new Dictionary<Guid, TrustedAllocation>();
    public IReadOnlySet<Guid> ApprovedAllocationIds { get; set; } = new HashSet<Guid>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> DonationItems { get; set; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> InventoryItems { get; set; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public IReadOnlyDictionary<Guid, TrustedDeliveryItemSource> AllocationItems { get; set; } = new Dictionary<Guid, TrustedDeliveryItemSource>();
    public TrustedDeliveryItemSource? Resolve(CreateDeliveryItemRequest item) => item.DonationItemId is Guid d ? DonationItems.GetValueOrDefault(d) : item.InventoryAllocationId is Guid a ? AllocationItems.GetValueOrDefault(a) : item.InventoryItemId is Guid i ? InventoryItems.GetValueOrDefault(i) : null;
}
