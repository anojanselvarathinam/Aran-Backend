namespace Aran.Api.Services;

public interface IEmailOtpRequestService
{
    /// <summary>
    /// Requests an email OTP. The operation intentionally has no result that
    /// distinguishes eligible accounts from unknown or ineligible addresses.
    /// </summary>
    Task RequestOtpAsync(string? email, CancellationToken cancellationToken);
}
