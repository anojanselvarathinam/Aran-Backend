using Aran.Api.Controllers;

namespace Aran.Api.Services;

public interface IEmailOtpVerificationService
{
    Task<LoginResult> VerifyAsync(string? email, string? otp, CancellationToken cancellationToken);
}
