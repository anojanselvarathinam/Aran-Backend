using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

public sealed class ResetPasswordRequest
{
    [Required, StringLength(100)]
    public string ResetToken { get; init; } = "";
    [Required, StringLength(128, MinimumLength = 12)]
    public string NewPassword { get; init; } = "";
}

public sealed class MobileRefreshRequest
{
    [Required, StringLength(100)]
    public string RefreshToken { get; init; } = "";
}

public sealed record PasswordResetAuthorization(string ResetToken, DateTimeOffset ExpiresAtUtc);
