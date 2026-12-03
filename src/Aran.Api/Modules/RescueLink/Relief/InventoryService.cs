using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.RescueLink.Donations;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Persistence-independent inventory rules and response mapping.</summary>
public sealed class InventoryService : IInventoryService
{
    public Task<IReadOnlyList<ReliefHubResponse>> ListReliefHubsAsync(CancellationToken cancellationToken = default) =>
        throw Deferred("Hub listing requires durable persistence.");

    public Task<ReliefHubResponse> AdminCreateReliefHubAsync(CreateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Hub creation requires trusted admin authorization and durable persistence.");

    public Task<ReliefHubResponse> AdminUpdateReliefHubAsync(Guid hubId, UpdateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Hub update requires trusted admin authorization and durable persistence.");

    public Task<IReadOnlyList<InventoryItemResponse>> AdminGetHubInventoryAsync(Guid hubId, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Inventory retrieval requires trusted admin authorization and durable persistence.");

    public Task<InventoryReceiptResponse> AdminRecordPhysicalReceiptAsync(CreateInventoryReceiptRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Receipt recording requires trusted admin authorization and durable receipt, donation, and inventory records.");

    public Task<InventoryAllocationResponse> AdminAllocateInventoryAsync(CreateInventoryAllocationRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Allocation requires trusted admin authorization, durable stock, and a verified approved relief request.");

    public Task<InventoryTransferResponse> AdminInitiateInventoryTransferAsync(CreateInventoryTransferRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default) =>
        throw Deferred("Transfer initiation requires trusted admin authorization and durable hub and inventory records.");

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
        var operationReference = NormalizeOperationReference(request.ReceiptOperationReference);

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
        if (receipts.Any(receipt => string.Equals(NormalizeOperationReference(receipt.ReceiptOperationReference), operationReference, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Receipt operation reference has already been used.");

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
            ReceiptOperationReference = operationReference,
            Notes = NormalizeOptional(request.Notes),
            ReceivedAtUtc = now
        };
        var transaction = CreateTransaction(inventoryItem, InventoryTransactionType.Receipt,
            request.ReceivedQuantity, availableAfter, inventoryItem.ReservedQuantity,
            inventoryItem.DistributedQuantity, receiptModel.ReceiptOperationReference, trustedActorUserId, now);
        return new InventoryReceiptPlan(receiptModel, transaction, availableAfter, inventoryItem.ReservedQuantity, inventoryItem.DistributedQuantity);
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
        ValidateOperationReference(operationReference);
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
            operationReference, trustedActorUserId, now);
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

    private static void ValidateOperationReference(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            throw new ValidationException("A nonblank operation reference of at most 128 characters is required.");
    }

    private static string NormalizeOperationReference(string value)
    {
        ValidateOperationReference(value);
        // Persistence must enforce uniqueness using this same trim + ordinal-ignore-case normalization.
        return value.Trim();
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

    private static InvalidOperationException Deferred(string message) => new(message);
}

internal sealed record InventoryReceiptPlan(InventoryReceipt Receipt, InventoryTransaction Transaction,
    decimal AvailableAfter, decimal ReservedAfter, decimal DistributedAfter);

internal sealed record InventoryAllocationPlan(InventoryAllocation Allocation, InventoryTransaction Transaction,
    decimal AvailableAfter, decimal ReservedAfter, decimal DistributedAfter);

/// <summary>Trusted verification material populated from server-side persistence, never request data.</summary>
internal sealed record VerifiedReliefRequest(Guid ReliefRequestId, bool IsApproved);
