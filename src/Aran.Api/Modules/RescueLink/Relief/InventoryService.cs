using System.ComponentModel.DataAnnotations;
using Aran.Api.Common;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Inventory application service; authorization, persistence and audit are delegated to shared infrastructure.</summary>
public sealed class InventoryService(
    IInventoryRepository repository,
    IDonationRepository donationRepository,
    AranDbContext db,
    IHttpContextAccessor httpContextAccessor,
    IAuthorizationService authorization,
    IModuleAudit audit,
    TimeProvider clock) : IInventoryService
{
    private const string AdminPolicy = "SharedAdmin";

    public async Task<IReadOnlyList<ReliefHubResponse>> ListReliefHubsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hubs = await repository.ListHubsAsync(isActive: true, cancellationToken);
        return hubs.Select(ToResponse).ToArray();
    }

    public async Task<ReliefHubResponse> AdminCreateReliefHubAsync(CreateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        var hub = BuildHub(request, CurrentUtcTimestamp());
        await repository.CreateHubAsync(hub, cancellationToken);
        audit.Record("RescueLink.Inventory", "hub_created", trustedAdminUserId.ToString("D"), hub.Id.ToString("D"));
        return ToResponse(hub);
    }

    public async Task<ReliefHubResponse> AdminUpdateReliefHubAsync(Guid hubId, UpdateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(hubId, nameof(hubId));
        ArgumentNullException.ThrowIfNull(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        var hub = await repository.GetHubByIdAsync(hubId, cancellationToken)
            ?? throw new KeyNotFoundException("Relief hub was not found.");
        var expectedActive = hub.IsActive;
        var expectedUpdatedAt = ValidateExpectedTimestamp(hub.UpdatedAtUtc);
        ReplaceHub(hub, request, NextUtcTimestamp(expectedUpdatedAt));
        await repository.UpdateHubAsync(hub, expectedActive, expectedUpdatedAt, cancellationToken);
        audit.Record("RescueLink.Inventory", "hub_updated", trustedAdminUserId.ToString("D"), hub.Id.ToString("D"));
        return ToResponse(hub);
    }

    public async Task<IReadOnlyList<InventoryItemResponse>> AdminGetHubInventoryAsync(Guid hubId, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        EnsureId(hubId, nameof(hubId));
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        _ = await repository.GetHubByIdAsync(hubId, cancellationToken)
            ?? throw new KeyNotFoundException("Relief hub was not found.");
        var items = await repository.GetInventoryItemsByHubIdAsync(hubId, cancellationToken);
        return items.Select(ToResponse).ToArray();
    }

    public async Task<InventoryReceiptResponse> AdminRecordPhysicalReceiptAsync(CreateInventoryReceiptRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        Validate(request);
        var hubId = request.ReliefHubId!.Value;
        var donationId = request.DonationId!.Value;
        var donationItemId = request.DonationItemId!.Value;
        var normalizedReference = OperationReferenceNormalizer.Normalize(request.ReceiptOperationReference);
        if (await repository.ReceiptOperationReferenceExistsAsync(normalizedReference.CanonicalKey, cancellationToken))
            throw new InvalidOperationException("Receipt operation reference has already been used.");

        var hub = await repository.GetHubByIdAsync(hubId, cancellationToken)
            ?? throw new KeyNotFoundException("Receiving hub was not found.");
        var donation = await donationRepository.GetByIdAsync(donationId, cancellationToken)
            ?? throw new KeyNotFoundException("Donation was not found.");
        var donatedItem = donation.Items.SingleOrDefault(item => item.Id == donationItemId)
            ?? throw new ValidationException("Donation item does not belong to the specified donation.");
        var matches = await repository.FindMatchingInventoryItemsAsync(hubId, donatedItem.Category,
            donatedItem.Name, donatedItem.UnitOfMeasurement, cancellationToken);
        if (matches.Count > 1)
            throw new InvalidOperationException("Multiple inventory items match the donated item at the receiving hub.");
        var now = CurrentUtcTimestamp();
        var createInventoryItem = matches.Count == 0
            ? new InventoryItem
            {
                Id = Guid.NewGuid(), ReliefHubId = hub.Id, Name = donatedItem.Name.Trim(),
                Category = donatedItem.Category, UnitOfMeasurement = donatedItem.UnitOfMeasurement.Trim(),
                AvailableQuantity = 0m, ReservedQuantity = 0m, DistributedQuantity = 0m, UpdatedAtUtc = now
            }
            : null;
        var inventoryItem = createInventoryItem ?? matches[0];
        var priorReceipts = await repository.GetReceiptsByDonationItemAsync(donationId, donationItemId, cancellationToken);
        var plan = PlanPhysicalReceipt(request, hub, inventoryItem, donation, donatedItem, priorReceipts,
            trustedAdminUserId, now);
        if (plan.MalformedHistoricalReceiptIds.Count != 0)
            throw new InvalidOperationException("Historical receipt references require data repair before this item can be received.");
        var previouslyReceived = SumReceiptQuantities(priorReceipts);
        await repository.RecordPhysicalReceiptAtomicallyAsync(plan.Receipt, plan.Transaction,
            inventoryItem.AvailableQuantity, inventoryItem.ReservedQuantity, inventoryItem.DistributedQuantity,
            donatedItem.Quantity, previouslyReceived, cancellationToken, createInventoryItem);
        audit.Record("RescueLink.Inventory", "physical_receipt_recorded", trustedAdminUserId.ToString("D"),
            plan.Receipt.Id.ToString("D"), "physical_receipt_confirmed");
        return ToResponse(plan.Receipt);
    }

    public async Task<InventoryAllocationResponse> AdminAllocateInventoryAsync(CreateInventoryAllocationRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        Validate(request);
        var itemId = request.InventoryItemId!.Value;
        var reliefRequestId = request.ReliefRequestId!.Value;
        var item = await repository.GetInventoryItemByIdAsync(itemId, cancellationToken)
            ?? throw new KeyNotFoundException("Inventory item was not found.");
        var hub = await repository.GetHubByIdAsync(item.ReliefHubId, cancellationToken)
            ?? throw new KeyNotFoundException("Inventory hub was not found.");
        var reliefRequest = await db.ReliefRequests.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == reliefRequestId, cancellationToken)
            ?? throw new KeyNotFoundException("Relief request was not found.");
        var approved = reliefRequest.Status is ReliefRequestStatus.Approved or ReliefRequestStatus.PartiallyFulfilled;
        var verification = new VerifiedReliefRequest(reliefRequest.Id, approved);
        var operationReference = $"inventory-allocation:{Guid.NewGuid():N}";
        var plan = PlanAllocation(request, item, hub, verification, trustedAdminUserId,
            operationReference, CurrentUtcTimestamp());
        await repository.CreateAllocationAtomicallyAsync(plan.Allocation, plan.Transaction,
            item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity, cancellationToken);
        audit.Record("RescueLink.Inventory", "inventory_allocated", trustedAdminUserId.ToString("D"),
            plan.Allocation.Id.ToString("D"), "approved_relief_request_allocation");
        return ToResponse(plan.Allocation);
    }

    public async Task<InventoryTransferResponse> AdminInitiateInventoryTransferAsync(CreateInventoryTransferRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireAdminAsync(trustedAdminUserId, cancellationToken);
        Validate(request);
        var sourceHubId = request.SourceReliefHubId!.Value;
        var destinationHubId = request.DestinationReliefHubId!.Value;
        var sourceItemId = request.SourceInventoryItemId!.Value;
        var sourceHub = await repository.GetHubByIdAsync(sourceHubId, cancellationToken)
            ?? throw new KeyNotFoundException("Source hub was not found.");
        var destinationHub = await repository.GetHubByIdAsync(destinationHubId, cancellationToken)
            ?? throw new KeyNotFoundException("Destination hub was not found.");
        var sourceItem = await repository.GetInventoryItemByIdAsync(sourceItemId, cancellationToken)
            ?? throw new KeyNotFoundException("Source inventory item was not found.");
        var transfer = PlanTransfer(request, sourceItem, sourceHub, destinationHub,
            trustedAdminUserId, CurrentUtcTimestamp());
        await repository.CreatePendingTransferAsync(transfer, cancellationToken);
        audit.Record("RescueLink.Inventory", "pending_transfer_created", trustedAdminUserId.ToString("D"),
            transfer.Id.ToString("D"), "stock_unchanged_pending_transfer");
        return ToResponse(transfer);
    }

    internal static ReliefHub BuildHub(CreateReliefHubRequest request, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        var now = ResolveUtc(utcNow);
        return new ReliefHub
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            Address = request.Address.Trim(),
            District = request.District.Trim(),
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            ContactName = NormalizeOptional(request.ContactName),
            ContactPhone = NormalizeOptional(request.ContactPhone),
            ContactEmail = NormalizeOptional(request.ContactEmail),
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    /// <summary>Applies full PUT replacement semantics, including nulling omitted optional values.</summary>
    internal static void ReplaceHub(ReliefHub hub, UpdateReliefHubRequest request, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        var now = ResolveUtc(utcNow);
        hub.Name = request.Name.Trim();
        hub.Address = request.Address.Trim();
        hub.District = request.District.Trim();
        hub.Latitude = request.Latitude;
        hub.Longitude = request.Longitude;
        hub.ContactName = NormalizeOptional(request.ContactName);
        hub.ContactPhone = NormalizeOptional(request.ContactPhone);
        hub.ContactEmail = NormalizeOptional(request.ContactEmail);
        hub.IsActive = request.IsActive!.Value;
        hub.UpdatedAtUtc = now;
    }

    internal static ReliefHubResponse ToResponse(ReliefHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return new ReliefHubResponse
        {
            Id = hub.Id,
            Name = hub.Name,
            District = hub.District,
            IsActive = hub.IsActive,
            CreatedAtUtc = hub.CreatedAtUtc,
            UpdatedAtUtc = hub.UpdatedAtUtc
        };
    }

    /// <summary>Validates a receipt against trusted records, then calculates stock without mutation.</summary>
    internal static InventoryReceiptPlan PlanPhysicalReceipt(
        CreateInventoryReceiptRequest request,
        ReliefHub hub,
        InventoryItem inventoryItem,
        Donation donation,
        DonationItem donationItem,
        IEnumerable<InventoryReceipt> trustedReceipts,
        Guid trustedActorUserId,
        DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(inventoryItem);
        ArgumentNullException.ThrowIfNull(donation);
        ArgumentNullException.ThrowIfNull(donationItem);
        ArgumentNullException.ThrowIfNull(trustedReceipts);
        Validate(request);
        EnsureActor(trustedActorUserId);
        var now = ResolveUtc(utcNow);
        EnsureBalances(inventoryItem.AvailableQuantity, inventoryItem.ReservedQuantity, inventoryItem.DistributedQuantity);
        var normalizedReference = OperationReferenceNormalizer.Normalize(request.ReceiptOperationReference);

        if (!hub.IsActive) throw new InvalidOperationException("Cannot receive stock at an inactive hub.");
        if (request.ReliefHubId != hub.Id || inventoryItem.ReliefHubId != hub.Id)
            throw new ValidationException("Requested hub and inventory item must match the active receiving hub.");
        if (request.DonationId != donation.Id || request.DonationItemId != donationItem.Id || donationItem.DonationId != donation.Id)
            throw new ValidationException("Donation item does not belong to the specified donation.");
        if (donation.Status is not DonationStatus.Accepted and not DonationStatus.AwaitingReceipt and not DonationStatus.PartiallyReceived)
            throw new InvalidOperationException("Only accepted, awaiting receipt, or partially received donations may be physically received. This lifecycle rule is provisional.");
        if (donationItem.Category != inventoryItem.Category ||
            !SameText(donationItem.Name, inventoryItem.Name) ||
            !SameText(donationItem.UnitOfMeasurement, inventoryItem.UnitOfMeasurement))
            throw new ValidationException("Donation item category, name, and unit must match the inventory item.");

        var receipts = trustedReceipts.ToList();
        var malformedHistoricalReceiptIds = new List<Guid>();
        foreach (var receipt in receipts)
        {
            // Historical values are data, not new input: apply V1 folding and trimming without
            // the input length limit so overlength legacy duplicates are still detected.
            NormalizedOperationReference historicalReference;
            try
            {
                historicalReference = OperationReferenceNormalizer.NormalizeHistorical(receipt.ReceiptOperationReference);
            }
            catch (ValidationException)
            {
                malformedHistoricalReceiptIds.Add(receipt.Id);
                continue;
            }

            if (receipt.ReceiptOperationReference.Length > 128)
                malformedHistoricalReceiptIds.Add(receipt.Id);
            if (OperationReferenceNormalizer.KeysEqual(historicalReference.CanonicalKey, normalizedReference.CanonicalKey))
                throw new InvalidOperationException("Receipt operation reference has already been used.");
        }

        var relevantReceipts = receipts.Where(receipt => receipt.DonationId == donation.Id && receipt.DonationItemId == donationItem.Id).ToList();
        if (donationItem.Quantity <= 0)
            throw new InvalidOperationException("The original donated item quantity must be positive.");
        if (relevantReceipts.Any(receipt => receipt.ReceivedQuantity < 0))
            throw new InvalidOperationException("Historical received quantities for this donation item cannot be negative.");
        var alreadyReceived = relevantReceipts.Aggregate(0m, (total, receipt) => checked(total + receipt.ReceivedQuantity));
        var cumulative = checked(alreadyReceived + request.ReceivedQuantity);
        if (cumulative > donationItem.Quantity)
            throw new InvalidOperationException("Cumulative receipts cannot exceed the original donated item quantity.");

        var availableAfter = checked(inventoryItem.AvailableQuantity + request.ReceivedQuantity);
        EnsureBalances(availableAfter, inventoryItem.ReservedQuantity, inventoryItem.DistributedQuantity);
        var receiptModel = new InventoryReceipt
        {
            Id = Guid.NewGuid(),
            ReliefHubId = hub.Id,
            InventoryItemId = inventoryItem.Id,
            DonationId = donation.Id,
            DonationItemId = donationItem.Id,
            ReceivedQuantity = request.ReceivedQuantity,
            ReceivingActorUserId = trustedActorUserId,
            ReceiptOperationReference = normalizedReference.Value,
            ReceiptOperationReferenceKey = normalizedReference.CanonicalKey.ToArray(),
            Notes = NormalizeOptional(request.Notes),
            ReceivedAtUtc = now
        };
        var transaction = CreateTransaction(inventoryItem, InventoryTransactionType.Receipt,
            request.ReceivedQuantity, availableAfter, inventoryItem.ReservedQuantity,
            inventoryItem.DistributedQuantity, receiptModel.ReceiptOperationReference, trustedActorUserId, now);
        return new InventoryReceiptPlan(receiptModel, transaction, availableAfter, inventoryItem.ReservedQuantity,
            inventoryItem.DistributedQuantity, malformedHistoricalReceiptIds);
    }

    /// <summary>Plans an allocation only when the caller supplies trusted approved-request verification.</summary>
    internal static InventoryAllocationPlan PlanAllocation(
        CreateInventoryAllocationRequest request,
        InventoryItem inventoryItem,
        ReliefHub hub,
        VerifiedReliefRequest reliefRequestVerification,
        Guid trustedActorUserId,
        string operationReference,
        DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inventoryItem);
        ArgumentNullException.ThrowIfNull(hub);
        Validate(request);
        EnsureActor(trustedActorUserId);
        var normalizedOperationReference = OperationReferenceNormalizer.Normalize(operationReference);
        var now = ResolveUtc(utcNow);
        EnsureBalances(inventoryItem.AvailableQuantity, inventoryItem.ReservedQuantity, inventoryItem.DistributedQuantity);
        var verification = reliefRequestVerification ?? throw new ArgumentNullException(nameof(reliefRequestVerification));
        if (verification.ReliefRequestId != request.ReliefRequestId)
            throw new ValidationException("Verified relief request does not match the requested relief request ID.");
        if (verification.ReliefRequestId == Guid.Empty || request.ReliefRequestId != verification.ReliefRequestId || request.InventoryItemId != inventoryItem.Id)
            throw new ValidationException("Request references must match the trusted request and inventory records.");
        if (!verification.IsApproved)
            throw new InvalidOperationException("Allocation requires server-verified approval of the relief request.");
        if (!hub.IsActive || inventoryItem.ReliefHubId != hub.Id)
            throw new InvalidOperationException("Inventory must belong to an active hub.");
        if (inventoryItem.Id != request.InventoryItemId)
            throw new ValidationException("Inventory item does not match the requested inventory item ID.");
        if (inventoryItem.AvailableQuantity < request.Quantity)
            throw new InvalidOperationException("Insufficient available stock.");

        var availableAfter = checked(inventoryItem.AvailableQuantity - request.Quantity);
        var reservedAfter = checked(inventoryItem.ReservedQuantity + request.Quantity);
        EnsureBalances(availableAfter, reservedAfter, inventoryItem.DistributedQuantity);
        if (checked(availableAfter + reservedAfter + inventoryItem.DistributedQuantity) !=
            checked(inventoryItem.AvailableQuantity + inventoryItem.ReservedQuantity + inventoryItem.DistributedQuantity))
            throw new InvalidOperationException("Allocation plan does not conserve stock.");
        var allocation = new InventoryAllocation
        {
            Id = Guid.NewGuid(),
            InventoryItemId = inventoryItem.Id,
            ReliefRequestId = request.ReliefRequestId!.Value,
            AllocatedQuantity = request.Quantity,
            Status = InventoryAllocationStatus.Allocated,
            AllocatingActorUserId = trustedActorUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var transaction = CreateTransaction(inventoryItem, InventoryTransactionType.Allocation,
            request.Quantity, availableAfter, reservedAfter, inventoryItem.DistributedQuantity,
            normalizedOperationReference.Value, trustedActorUserId, now);
        if (transaction.AvailableQuantityAfter != availableAfter || transaction.ReservedQuantityAfter != reservedAfter || transaction.DistributedQuantityAfter != inventoryItem.DistributedQuantity)
            throw new InvalidOperationException("Allocation transaction snapshot does not match its planned balances.");
        return new InventoryAllocationPlan(allocation, transaction, availableAfter, reservedAfter, inventoryItem.DistributedQuantity);
    }

    /// <summary>Creates a pending transfer record without dispatching stock or crediting its destination.</summary>
    internal static InventoryTransfer PlanTransfer(
        CreateInventoryTransferRequest request,
        InventoryItem sourceItem,
        ReliefHub sourceHub,
        ReliefHub destinationHub,
        Guid trustedActorUserId,
        DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sourceItem);
        ArgumentNullException.ThrowIfNull(sourceHub);
        ArgumentNullException.ThrowIfNull(destinationHub);
        Validate(request);
        EnsureActor(trustedActorUserId);
        var now = ResolveUtc(utcNow);
        EnsureBalances(sourceItem.AvailableQuantity, sourceItem.ReservedQuantity, sourceItem.DistributedQuantity);
        if (sourceHub.Id != request.SourceReliefHubId || destinationHub.Id != request.DestinationReliefHubId)
            throw new ValidationException("Source and destination hub records must match the requested hub IDs.");
        if (sourceHub.Id == destinationHub.Id)
            throw new ValidationException("Source and destination hubs must differ.");
        if (!sourceHub.IsActive || !destinationHub.IsActive)
            throw new InvalidOperationException("Both transfer hubs must be active.");
        if (sourceItem.Id != request.SourceInventoryItemId || sourceItem.ReliefHubId != sourceHub.Id)
            throw new ValidationException("Source inventory item must belong to the source hub.");
        if (sourceItem.AvailableQuantity < request.Quantity)
            throw new InvalidOperationException("Insufficient available stock for transfer.");

        // Initiating a transfer records intent only. Stock changes occur on later dispatch/receipt workflows.

        return new InventoryTransfer
        {
            Id = Guid.NewGuid(),
            SourceReliefHubId = sourceHub.Id,
            DestinationReliefHubId = destinationHub.Id,
            SourceInventoryItemId = sourceItem.Id,
            DestinationInventoryItemId = null,
            TransferQuantity = request.Quantity,
            Status = InventoryTransferStatus.Pending,
            InitiatingActorUserId = trustedActorUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ReceivedAtUtc = null
        };
    }

    internal static InventoryItemResponse ToResponse(InventoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new InventoryItemResponse
        {
            Id = item.Id,
            ReliefHubId = item.ReliefHubId,
            Name = item.Name,
            Category = item.Category,
            UnitOfMeasurement = item.UnitOfMeasurement,
            AvailableQuantity = item.AvailableQuantity,
            ReservedQuantity = item.ReservedQuantity,
            DistributedQuantity = item.DistributedQuantity,
            UpdatedAtUtc = item.UpdatedAtUtc
        };
    }

    internal static InventoryReceiptResponse ToResponse(InventoryReceipt receipt) => new()
    {
        Id = receipt.Id,
        ReliefHubId = receipt.ReliefHubId,
        InventoryItemId = receipt.InventoryItemId,
        DonationId = receipt.DonationId,
        DonationItemId = receipt.DonationItemId,
        ReceivedQuantity = receipt.ReceivedQuantity,
        ReceiptOperationReference = receipt.ReceiptOperationReference,
        ReceivedAtUtc = receipt.ReceivedAtUtc
    };

    internal static InventoryAllocationResponse ToResponse(InventoryAllocation allocation) => new()
    {
        Id = allocation.Id,
        InventoryItemId = allocation.InventoryItemId,
        ReliefRequestId = allocation.ReliefRequestId,
        AllocatedQuantity = allocation.AllocatedQuantity,
        Status = allocation.Status,
        CreatedAtUtc = allocation.CreatedAtUtc,
        UpdatedAtUtc = allocation.UpdatedAtUtc
    };

    internal static InventoryTransferResponse ToResponse(InventoryTransfer transfer) => new()
    {
        Id = transfer.Id,
        SourceReliefHubId = transfer.SourceReliefHubId,
        DestinationReliefHubId = transfer.DestinationReliefHubId,
        SourceInventoryItemId = transfer.SourceInventoryItemId,
        DestinationInventoryItemId = transfer.DestinationInventoryItemId,
        TransferQuantity = transfer.TransferQuantity,
        Status = transfer.Status,
        CreatedAtUtc = transfer.CreatedAtUtc,
        UpdatedAtUtc = transfer.UpdatedAtUtc,
        ReceivedAtUtc = transfer.ReceivedAtUtc
    };

    private static InventoryTransaction CreateTransaction(InventoryItem item, InventoryTransactionType type,
        decimal quantity, decimal availableAfter, decimal reservedAfter, decimal distributedAfter,
        string operationReference, Guid actorUserId, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        InventoryItemId = item.Id,
        Type = type,
        Quantity = quantity,
        AvailableQuantityBefore = item.AvailableQuantity,
        ReservedQuantityBefore = item.ReservedQuantity,
        DistributedQuantityBefore = item.DistributedQuantity,
        AvailableQuantityAfter = availableAfter,
        ReservedQuantityAfter = reservedAfter,
        DistributedQuantityAfter = distributedAfter,
        RelatedOperationReference = operationReference,
        ActorUserId = actorUserId,
        TimestampUtc = now
    };

    private static void EnsureBalances(decimal available, decimal reserved, decimal distributed)
    {
        if (available < 0 || reserved < 0 || distributed < 0)
            throw new InvalidOperationException("Inventory balances cannot be negative.");
    }

    private static void EnsureActor(Guid actorUserId)
    {
        if (actorUserId == Guid.Empty) throw new ArgumentException("A trusted actor identity is required.", nameof(actorUserId));
    }

    private static void EnsureId(Guid id, string parameterName)
    {
        if (id == Guid.Empty) throw new ArgumentException("A nonempty identifier is required.", parameterName);
    }

    private static DateTime ResolveUtc(DateTime? value)
    {
        var timestamp = value ?? DateTime.UtcNow;
        if (timestamp.Kind != DateTimeKind.Utc) throw new ArgumentException("Timestamp must be UTC.", nameof(value));
        return timestamp;
    }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool SameText(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static void Validate(object instance)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true))
            throw new ValidationException(string.Join(" ", results.Select(result => result.ErrorMessage)));
    }

    private async Task RequireAdminAsync(Guid trustedAdminUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureActor(trustedAdminUserId);
        var principal = httpContextAccessor.HttpContext?.User;
        var subjects = principal?.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var subjectId)
            || subjectId == Guid.Empty || subjectId != trustedAdminUserId)
            throw new UnauthorizedAccessException("A matching authenticated administrator identity is required.");
        if (!(await authorization.AuthorizeAsync(principal!, null, AdminPolicy)).Succeeded)
            throw new UnauthorizedAccessException("The authenticated caller is not authorized for this inventory operation.");
    }

    private DateTime CurrentUtcTimestamp() => TruncateToPostgresPrecision(clock.GetUtcNow().UtcDateTime);

    private DateTime NextUtcTimestamp(DateTime expectedUpdatedAtUtc)
    {
        var now = CurrentUtcTimestamp();
        if (now > expectedUpdatedAtUtc) return now;
        if (expectedUpdatedAtUtc.Ticks > DateTime.MaxValue.Ticks - 10)
            throw new ValidationException("Hub timestamp cannot be advanced further.");
        return new DateTime(expectedUpdatedAtUtc.Ticks + 10, DateTimeKind.Utc);
    }

    private static DateTime ValidateExpectedTimestamp(DateTime timestamp)
    {
        if (timestamp.Kind != DateTimeKind.Utc)
            throw new ValidationException("Hub concurrency timestamp must be UTC.");
        if (timestamp.Ticks % 10 != 0)
            throw new DbUpdateConcurrencyException("Hub timestamp does not match PostgreSQL microsecond precision.");
        return timestamp;
    }

    private static DateTime TruncateToPostgresPrecision(DateTime timestamp) =>
        new(timestamp.Ticks - timestamp.Ticks % 10, DateTimeKind.Utc);

    private static decimal SumReceiptQuantities(IEnumerable<InventoryReceipt> receipts)
    {
        decimal total = 0;
        foreach (var receipt in receipts)
        {
            if (receipt.ReceivedQuantity < 0)
                throw new InvalidOperationException($"Historical receipt {receipt.Id} has a negative quantity.");
            total = checked(total + receipt.ReceivedQuantity);
        }
        return total;
    }
}

/// <summary>
/// A non-mutating receipt plan. Callers must surface malformed historical reference IDs for
/// data repair/monitoring; blank references cannot collide with a validated nonblank input,
/// while overlength references are still compared after trimming.
/// </summary>
internal sealed record InventoryReceiptPlan(InventoryReceipt Receipt, InventoryTransaction Transaction,
    decimal AvailableAfter, decimal ReservedAfter, decimal DistributedAfter,
    IReadOnlyList<Guid> MalformedHistoricalReceiptIds);

internal sealed record InventoryAllocationPlan(InventoryAllocation Allocation, InventoryTransaction Transaction,
    decimal AvailableAfter, decimal ReservedAfter, decimal DistributedAfter);

/// <summary>Trusted verification material populated from server-side persistence, never request data.</summary>
internal sealed record VerifiedReliefRequest(Guid ReliefRequestId, bool IsApproved);
