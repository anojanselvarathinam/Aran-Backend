namespace Aran.Api.DTOs.Authentication;

public sealed record RegisterResponse(
    Guid UserId,
    string Role,
    string AccountStatus,
    bool VerificationRequired);
