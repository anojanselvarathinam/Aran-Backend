using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

public sealed class LoginRequest : IValidatableObject
{
    private string _email = string.Empty;

    [StringLength(254)]
    public string Email
    {
        get => _email;
        init => _email = value?.Trim() ?? string.Empty;
    }

    [StringLength(254)]
    public string? Identifier { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Email) && string.IsNullOrWhiteSpace(Identifier))
            yield return new ValidationResult("An email or identifier is required.");
        if (!string.IsNullOrWhiteSpace(Email) && !new EmailAddressAttribute().IsValid(Email))
            yield return new ValidationResult("The Email field is not a valid e-mail address.", new[] { nameof(Email) });
        if (!string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Identifier) &&
            !string.Equals(Email.Trim(), Identifier.Trim(), StringComparison.OrdinalIgnoreCase))
            yield return new ValidationResult("Conflicting login identifiers.");
    }

    [Required]
    public string Password { get; init; } = string.Empty;
}
