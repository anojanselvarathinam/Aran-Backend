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
    InvalidInput,
    // Some, but not all, service-provider details were sent: the registration is refused
    // instead of silently creating a customer account without a provider application.
    IncompleteProviderDetails
}

public sealed record RegistrationResult(
    RegistrationResultKind Kind,
    RegisterResponse? Response = null);
