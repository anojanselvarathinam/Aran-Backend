using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

public sealed class EmailOtpVerifyRequest
{
    private string _email = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email { get => _email; init => _email = value?.Trim() ?? string.Empty; }

    [Required]
    [RegularExpression("^[0-9]{6}$")]
    public string Otp { get; init; } = string.Empty;
}
