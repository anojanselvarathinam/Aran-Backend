namespace Aran.Api.Infrastructure.Persistence.Entities;

/// <summary>
/// Links an Aran user to a Google or Facebook account. One provider account
/// maps to exactly one Aran user (unique Provider + ProviderUserId).
/// </summary>
public class UserExternalLogin
{
    public Guid ExternalLoginId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>"google" or "facebook".</summary>
    public required string Provider { get; set; }

    /// <summary>The provider's stable user id (Google "sub", Facebook user id).</summary>
    public required string ProviderUserId { get; set; }

    public string? Email { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset LastUsedAtUtc { get; set; }
}
