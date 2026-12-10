using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

public sealed record ProfileResponse(string DisplayName, string? ProfileImageUrl,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record ProfileContactResponse(string Email);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateProfileRequest : IValidatableObject
{
    private string _displayName = string.Empty;

    [Required]
    [StringLength(100)]
    public string DisplayName
    {
        get => _displayName;
        init => _displayName = value?.Trim() ?? string.Empty;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (DisplayName.Any(char.IsControl))
            yield return new ValidationResult("Display name must not contain control characters.", [nameof(DisplayName)]);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateProfileImageRequest : IValidatableObject
{
    // Required presence is distinct from null, which explicitly removes the image.
    [JsonRequired]
    public required string? ProfileImageUrl { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ProfileImageUrl is null) yield break;
        var value = ProfileImageUrl;
        if (value.Any(char.IsWhiteSpace) || value.Any(char.IsControl) || value.Contains('\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) ||
            !uri.IsWellFormedOriginalString() || !string.IsNullOrEmpty(uri.UserInfo) ||
            value.Split('/').ElementAtOrDefault(2)?.Contains('@') == true)
            yield return new ValidationResult("Profile image must be an absolute HTTPS URL without credentials.", [nameof(ProfileImageUrl)]);
    }
}
