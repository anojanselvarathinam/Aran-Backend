using System.Text.Json.Serialization;

namespace Aran.Api.DTOs.Authentication;

public sealed record LoginResponse(
    Guid UserId,
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<string> Roles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RefreshToken = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? AbsoluteExpiresAtUtc = null);

public sealed record AdminRefreshRequest(string RefreshToken);
public sealed record AdminRefreshResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAtUtc,
    string RefreshToken, DateTimeOffset AbsoluteExpiresAtUtc);
