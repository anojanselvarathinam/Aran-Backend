using Aran.Api.DTOs.Authentication;

namespace Aran.Api.Controllers;

public interface IRegistrationService
{
    Task<RegistrationResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken);
}

public enum RegistrationResultKind
{
    Created,
    InvalidRole,
    Conflict,
    RoleUnavailable
}

public sealed record RegistrationResult(
    RegistrationResultKind Kind,
    RegisterResponse? Response = null);
