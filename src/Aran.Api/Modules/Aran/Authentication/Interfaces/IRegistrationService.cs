using Aran.Api.DTOs.Authentication;

namespace Aran.Api.Controllers;

public interface IRegistrationService
{
    Task<RegistrationResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken);
    Task<bool> VerifyOtpAsync(string email, string otp, CancellationToken cancellationToken);
    Task ResendOtpAsync(string email, CancellationToken cancellationToken);
}

public enum RegistrationResultKind
{
    Created,
    InvalidRole,
    Conflict,
    RoleUnavailable,
    InvalidInput
}

public sealed record RegistrationResult(
    RegistrationResultKind Kind,
    RegisterResponse? Response = null);
