namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>
/// Donation operations. Methods requiring trusted identity or persistence are declared
/// for integration but are intentionally not implemented until those dependencies exist.
/// </summary>
public interface IDonationService
{
    Task<DonationResponse> CreateDonationAsync(CreateDonationRequest request, Guid trustedDonorUserId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DonationResponse>> GetMyDonationsAsync(Guid trustedDonorUserId, CancellationToken cancellationToken = default);

    Task<DonationResponse> GetDonationByIdAsync(Guid donationId, Guid trustedCallerUserId, CancellationToken cancellationToken = default);

    Task<DonationResponse> UpdateOrWithdrawDonationAsync(Guid donationId, Guid trustedDonorUserId, UpdateDonationRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DonationResponse>> AdminListDonationsAsync(DonationStatus? status, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<DonationResponse> AdminReviewDonationAsync(Guid donationId, Guid trustedAdminUserId, ReviewDonationRequest request, CancellationToken cancellationToken = default);
}
