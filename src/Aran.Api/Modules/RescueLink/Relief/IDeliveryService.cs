namespace Aran.Api.Modules.RescueLink.Relief;

public interface IDeliveryService
{
    Task<DeliveryResponse> AdminCreateDeliveryAsync(CreateDeliveryRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DeliveryResponse>> GetMyDeliveriesAsync(Guid trustedActorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> GetDeliveryByIdAsync(Guid deliveryId, Guid trustedActorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> RespondToAssignmentAsync(Guid deliveryId, DeliveryAcceptanceRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> ConfirmPickupAsync(Guid deliveryId, DeliveryPickupRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> UpdateDeliveryStatusAsync(Guid deliveryId, UpdateDeliveryStatusRequest request, Guid trustedActorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> ConfirmDeliveryReceiptAsync(Guid deliveryId, ConfirmDeliveryRequest request, Guid trustedReceivingActorUserId, CancellationToken cancellationToken = default);
    Task<PickupCredentialResponse> IssuePickupCredentialAsync(Guid deliveryId, Guid trustedDonorUserId, CancellationToken cancellationToken = default);
    Task<DeliveryResponse> VerifyPickupCredentialAsync(Guid deliveryId, VerifyPickupCredentialRequest request, Guid trustedVolunteerUserId, CancellationToken cancellationToken = default);
}
