namespace Aran.Api.Modules.RescueLink.Relief;

public interface IScreeningService
{
    Task<ScreeningResultResponse> AdminAnalyzeRequestAsync(Guid requestId, AnalyzeScreeningRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ScreeningResultResponse>> AdminGetFlaggedRequestsAsync(Guid trustedAdminUserId, CancellationToken cancellationToken = default);

    Task<ScreeningResultResponse> AdminReviewScreeningAsync(Guid screeningResultId, ReviewScreeningRequest request, Guid trustedAdminUserId, CancellationToken cancellationToken = default);
}
