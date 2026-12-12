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
    [StringLength(128, MinimumLength = 8)]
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

    // Optional service-provider details. When all are present, a pending
    // provider application is created with the account so it reaches the
    // admin review queue.
    [StringLength(150), RegularExpression("[^\\u0000]*")]
    public string? ProviderSpecialization { get; init; }

    [Range(0, 80)]
    public int? ProviderExperienceYears { get; init; }

    [StringLength(250), RegularExpression("[^\\u0000]*")]
    public string? ProviderServiceArea { get; init; }

    [StringLength(2000), RegularExpression("[^\\u0000]*")]
    public string? ProviderDescription { get; init; }
}
