using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

public sealed class RegisterRequest
{
    private string _email = string.Empty;
    private string _displayName = string.Empty;
    private string _role = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email
    {
        get => _email;
        init => _email = value?.Trim() ?? string.Empty;
    }

    [Required]
    [StringLength(128, MinimumLength = 12)]
    public string Password { get; init; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string DisplayName
    {
        get => _displayName;
        init => _displayName = value?.Trim() ?? string.Empty;
    }

    [Required]
    public string Role
    {
        get => _role;
        init => _role = value?.Trim() ?? string.Empty;
    }

    public string MobileNumber { get; init; } = string.Empty;

    public bool AcceptTerms { get; init; }

    public bool AcceptPrivacy { get; init; }
}
