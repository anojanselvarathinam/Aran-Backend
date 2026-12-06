namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Inventory operations. Implementations remain deferred until trusted server-side
/// authorization and durable persistence are available.
/// </summary>
public interface IInventoryService
{
    Task<IReadOnlyList<ReliefHubResponse>> ListReliefHubsAsync(CancellationToken cancellationToken = default);

    Task<ReliefHubResponse> AdminCreateReliefHubAsync(CreateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<ReliefHubResponse> AdminUpdateReliefHubAsync(Guid hubId, UpdateReliefHubRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryItemResponse>> AdminGetHubInventoryAsync(Guid hubId, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<InventoryReceiptResponse> AdminRecordPhysicalReceiptAsync(CreateInventoryReceiptRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<InventoryAllocationResponse> AdminAllocateInventoryAsync(CreateInventoryAllocationRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<InventoryTransferResponse> AdminInitiateInventoryTransferAsync(CreateInventoryTransferRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);
}
