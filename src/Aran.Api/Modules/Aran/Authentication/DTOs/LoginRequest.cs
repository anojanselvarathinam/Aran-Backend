using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

public sealed class LoginRequest
{
    private string _email = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email
    {
        get => _email;
        init => _email = value?.Trim() ?? string.Empty;
    }

    [Required]
    public string Password { get; init; } = string.Empty;
}
