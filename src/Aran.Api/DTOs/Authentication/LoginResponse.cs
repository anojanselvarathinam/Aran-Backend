namespace Aran.Api.DTOs.Authentication;

public sealed record LoginResponse(
    Guid UserId,
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<string> Roles);
